using System.Runtime.InteropServices;

namespace InternetRadio.Services.Visualizer;

/// <summary>
/// An OpenGL context that draws off screen, so projectM's frames can be copied into WPF (which can't host a GL window
/// inside a transparent, rounded widget). It renders into a pbuffer, or into a hidden window if pbuffers aren't
/// available. Everything here must run on one thread: the visualizer's render thread.
/// </summary>
internal sealed unsafe class OffscreenGl : IDisposable
{
    private static readonly string ClassName = "InternetRadioGL_" + Environment.ProcessId;
    private static bool _classRegistered;

    private readonly IntPtr _hwnd;
    private readonly IntPtr _windowDc;
    private IntPtr _ctx;
    private IntPtr _pbuffer;
    private IntPtr _pbufferDc;
    private int _pbufferFormat;

    private readonly delegate* unmanaged[Stdcall]<IntPtr, int, int, int, int*, IntPtr> _createPbuffer;
    private readonly delegate* unmanaged[Stdcall]<IntPtr, IntPtr> _getPbufferDc;
    private readonly delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int> _releasePbufferDc;
    private readonly delegate* unmanaged[Stdcall]<IntPtr, int> _destroyPbuffer;
    private delegate* unmanaged[Stdcall]<uint, uint, void> _bindFramebuffer;

    public OffscreenGl(int width, int height)
    {
        Width = width;
        Height = height;

        _hwnd = CreateHiddenWindow(width, height);
        _windowDc = Gl.GetDC(_hwnd);
        var pfd = new Gl.PixelFormatDescriptor
        {
            nSize = (ushort)sizeof(Gl.PixelFormatDescriptor),
            nVersion = 1,
            dwFlags = Gl.PFD_DRAW_TO_WINDOW | Gl.PFD_SUPPORT_OPENGL | Gl.PFD_DOUBLEBUFFER,
            cColorBits = 32,
            cAlphaBits = 8,
            cDepthBits = 24,
            cStencilBits = 8,
        };
        int format = Gl.ChoosePixelFormat(_windowDc, ref pfd);
        if (format == 0 || !Gl.SetPixelFormat(_windowDc, format, ref pfd))
            throw new InvalidOperationException("This PC's graphics driver didn't accept an OpenGL pixel format.");
        var windowCtx = Gl.wglCreateContext(_windowDc);
        if (windowCtx == IntPtr.Zero || !Gl.wglMakeCurrent(_windowDc, windowCtx))
            throw new InvalidOperationException("Couldn't create an OpenGL context. The graphics driver may not support OpenGL.");

        var choose = (delegate* unmanaged[Stdcall]<IntPtr, int*, float*, uint, int*, uint*, int>)Gl.wglGetProcAddress("wglChoosePixelFormatARB");
        _createPbuffer = (delegate* unmanaged[Stdcall]<IntPtr, int, int, int, int*, IntPtr>)Gl.wglGetProcAddress("wglCreatePbufferARB");
        _getPbufferDc = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Gl.wglGetProcAddress("wglGetPbufferDCARB");
        _releasePbufferDc = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Gl.wglGetProcAddress("wglReleasePbufferDCARB");
        _destroyPbuffer = (delegate* unmanaged[Stdcall]<IntPtr, int>)Gl.wglGetProcAddress("wglDestroyPbufferARB");

        _ctx = windowCtx;
        if (choose != null && _createPbuffer != null && _getPbufferDc != null && _releasePbufferDc != null && _destroyPbuffer != null)
        {
            int* attribs = stackalloc int[]
            {
                Gl.WGL_DRAW_TO_PBUFFER_ARB, 1, Gl.WGL_SUPPORT_OPENGL_ARB, 1,
                Gl.WGL_ACCELERATION_ARB, Gl.WGL_FULL_ACCELERATION_ARB, Gl.WGL_PIXEL_TYPE_ARB, Gl.WGL_TYPE_RGBA_ARB,
                Gl.WGL_RED_BITS_ARB, 8, Gl.WGL_GREEN_BITS_ARB, 8, Gl.WGL_BLUE_BITS_ARB, 8, Gl.WGL_ALPHA_BITS_ARB, 8,
                Gl.WGL_DEPTH_BITS_ARB, 24, Gl.WGL_STENCIL_BITS_ARB, 8, Gl.WGL_DOUBLE_BUFFER_ARB, 0, 0,
            };
            int pf;
            uint count;
            if (choose(_windowDc, attribs, null, 1, &pf, &count) != 0 && count > 0)
            {
                _pbufferFormat = pf;
                if (CreatePbuffer(width, height, out var pb, out var pbDc))
                {
                    var ctx = Gl.wglCreateContext(pbDc);
                    if (ctx != IntPtr.Zero && Gl.wglMakeCurrent(pbDc, ctx))
                    {
                        _pbuffer = pb;
                        _pbufferDc = pbDc;
                        _ctx = ctx;
                        Gl.wglDeleteContext(windowCtx);
                    }
                    else
                    {
                        if (ctx != IntPtr.Zero) Gl.wglDeleteContext(ctx);
                        _releasePbufferDc(pb, pbDc);
                        _destroyPbuffer(pb);
                        Gl.wglMakeCurrent(_windowDc, windowCtx);
                    }
                }
            }
        }

        if (!UsesPbuffer) Gl.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, width, height, Gl.SWP_NOMOVE | Gl.SWP_NOZORDER | Gl.SWP_NOACTIVATE);

        Version = Gl.GetString(Gl.GL_VERSION);
        Renderer = Gl.GetString(Gl.GL_RENDERER);
        if (!IsVersionAtLeast(Version, 3, 3))
            throw new InvalidOperationException($"The visualizer needs OpenGL 3.3, but this PC's graphics driver offers {Version}.");

        uint glew = Gl.glewInit();
        if (glew != 0) throw new InvalidOperationException($"OpenGL extensions couldn't be loaded (GLEW error {glew}).");
        _bindFramebuffer = (delegate* unmanaged[Stdcall]<uint, uint, void>)Gl.wglGetProcAddress("glBindFramebuffer");
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool UsesPbuffer => _pbuffer != IntPtr.Zero;
    public string Version { get; }
    public string Renderer { get; }

    public void Resize(int width, int height)
    {
        if (width == Width && height == Height) return;
        if (UsesPbuffer)
        {
            if (!CreatePbuffer(width, height, out var pb, out var pbDc)) return;
            if (!Gl.wglMakeCurrent(pbDc, _ctx))
            {
                _releasePbufferDc(pb, pbDc);
                _destroyPbuffer(pb);
                Gl.wglMakeCurrent(_pbufferDc, _ctx);
                return;
            }
            _releasePbufferDc(_pbuffer, _pbufferDc);
            _destroyPbuffer(_pbuffer);
            _pbuffer = pb;
            _pbufferDc = pbDc;
        }
        else
        {
            Gl.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, width, height, Gl.SWP_NOMOVE | Gl.SWP_NOZORDER | Gl.SWP_NOACTIVATE);
        }
        Width = width;
        Height = height;
    }

    /// <summary>Copies the finished frame (bottom-up rows, BGRA) into <paramref name="dest"/>.</summary>
    public void ReadPixels(byte* dest)
    {
        if (_bindFramebuffer != null) _bindFramebuffer(Gl.GL_READ_FRAMEBUFFER, 0);
        Gl.glReadBuffer(UsesPbuffer ? Gl.GL_FRONT : Gl.GL_BACK);
        Gl.glPixelStorei(Gl.GL_PACK_ALIGNMENT, 4);
        Gl.glReadPixels(0, 0, Width, Height, Gl.GL_BGRA, Gl.GL_UNSIGNED_BYTE, dest);
    }

    /// <summary>Handles messages for the hidden window so it never holds up system broadcasts.</summary>
    public void PumpMessages()
    {
        Msg msg;
        while (PeekMessageW(&msg, _hwnd, 0, 0, 1) != 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    public void Dispose()
    {
        Gl.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
        if (_ctx != IntPtr.Zero) Gl.wglDeleteContext(_ctx);
        _ctx = IntPtr.Zero;
        if (_pbuffer != IntPtr.Zero)
        {
            _releasePbufferDc(_pbuffer, _pbufferDc);
            _destroyPbuffer(_pbuffer);
            _pbuffer = IntPtr.Zero;
        }
        if (_windowDc != IntPtr.Zero) Gl.ReleaseDC(_hwnd, _windowDc);
        if (_hwnd != IntPtr.Zero) Gl.DestroyWindow(_hwnd);
    }

    private bool CreatePbuffer(int width, int height, out IntPtr pbuffer, out IntPtr dc)
    {
        int* none = stackalloc int[] { 0 };
        pbuffer = _createPbuffer(_windowDc, _pbufferFormat, width, height, none);
        dc = pbuffer != IntPtr.Zero ? _getPbufferDc(pbuffer) : IntPtr.Zero;
        if (pbuffer != IntPtr.Zero && dc == IntPtr.Zero) _destroyPbuffer(pbuffer);
        return dc != IntPtr.Zero;
    }

    private static IntPtr CreateHiddenWindow(int width, int height)
    {
        var instance = Gl.GetModuleHandleW(null);
        if (!_classRegistered)
        {
            var wc = new Gl.WndClassEx
            {
                cbSize = (uint)Marshal.SizeOf<Gl.WndClassEx>(),
                style = Gl.CS_OWNDC,
                lpfnWndProc = Gl.GetProcAddress(Gl.GetModuleHandleW("user32.dll"), "DefWindowProcW"),
                hInstance = instance,
                lpszClassName = ClassName,
            };
            if (Gl.RegisterClassExW(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* already registered */)
                throw new InvalidOperationException("Couldn't register the visualizer's window class.");
            _classRegistered = true;
        }
        var hwnd = Gl.CreateWindowExW(Gl.WS_EX_TOOLWINDOW | Gl.WS_EX_NOACTIVATE, ClassName, App.AppName + " visualizer",
            Gl.WS_POPUP | Gl.WS_CLIPCHILDREN | Gl.WS_CLIPSIBLINGS, 0, 0, width, height, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("Couldn't create the visualizer's drawing surface.");
        return hwnd;
    }

    private static bool IsVersionAtLeast(string version, int major, int minor)
    {
        var parts = version.Split(' ')[0].Split('.');
        return parts.Length >= 2 && int.TryParse(parts[0], out int a) && int.TryParse(parts[1], out int b) &&
               (a > major || (a == major && b >= minor));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int x, y;
    }

    [DllImport("user32.dll")] private static extern int PeekMessageW(Msg* msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern int TranslateMessage(Msg* msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(Msg* msg);
}
