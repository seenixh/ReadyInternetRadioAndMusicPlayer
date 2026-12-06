using System.Runtime.InteropServices;

namespace InternetRadio.Services.Visualizer;

/// <summary>libprojectM 4 C API (projectM-4.dll, built by tools\build-projectm.cmd).</summary>
internal static unsafe class ProjectM
{
    private const string Lib = "projectM-4.dll";

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr projectm_create();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_destroy(IntPtr instance);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_load_preset_data(IntPtr instance, [MarshalAs(UnmanagedType.LPUTF8Str)] string data,
        [MarshalAs(UnmanagedType.U1)] bool smoothTransition);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint projectm_pcm_get_max_samples();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_pcm_add_float(IntPtr instance, float* samples, uint count, int channels);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_opengl_render_frame(IntPtr instance);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_window_size(IntPtr instance, nuint width, nuint height);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_mesh_size(IntPtr instance, nuint width, nuint height);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_fps(IntPtr instance, int fps);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_preset_duration(IntPtr instance, double seconds);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_soft_cut_duration(IntPtr instance, double seconds);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_hard_cut_enabled(IntPtr instance, [MarshalAs(UnmanagedType.U1)] bool enabled);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_hard_cut_duration(IntPtr instance, double seconds);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_hard_cut_sensitivity(IntPtr instance, float sensitivity);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_beat_sensitivity(IntPtr instance, float sensitivity);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_aspect_correction(IntPtr instance, [MarshalAs(UnmanagedType.U1)] bool enabled);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_preset_locked(IntPtr instance, [MarshalAs(UnmanagedType.U1)] bool locked);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    private static extern void projectm_set_texture_search_paths(IntPtr instance, IntPtr* paths, nuint count);

    /// <summary>Passes the folders as UTF-8 C strings (the marshaller can't do UTF-8 string arrays).</summary>
    public static void SetTextureSearchPaths(IntPtr instance, params string[] paths)
    {
        var native = stackalloc IntPtr[paths.Length];
        try
        {
            for (int i = 0; i < paths.Length; i++) native[i] = Marshal.StringToCoTaskMemUTF8(paths[i]);
            projectm_set_texture_search_paths(instance, native, (nuint)paths.Length);
        }
        finally
        {
            for (int i = 0; i < paths.Length; i++)
                if (native[i] != IntPtr.Zero) Marshal.FreeCoTaskMem(native[i]);
        }
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_preset_switch_requested_event_callback(IntPtr instance,
        delegate* unmanaged[Cdecl]<byte, IntPtr, void> callback, IntPtr userData);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_set_preset_switch_failed_event_callback(IntPtr instance,
        delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void> callback, IntPtr userData);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr projectm_get_version_string();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void projectm_free_string(IntPtr str);
}

/// <summary>The few OpenGL, WGL, GDI and window functions the offscreen renderer needs.</summary>
internal static unsafe class Gl
{
    public const uint GL_UNSIGNED_BYTE = 0x1401;
    public const uint GL_BGRA = 0x80E1;
    public const uint GL_FRONT = 0x0404;
    public const uint GL_BACK = 0x0405;
    public const uint GL_PACK_ALIGNMENT = 0x0D05;
    public const uint GL_COLOR_BUFFER_BIT = 0x4000;
    public const uint GL_READ_FRAMEBUFFER = 0x8CA8;
    public const uint GL_VERSION = 0x1F02;
    public const uint GL_RENDERER = 0x1F01;

    [DllImport("opengl32.dll", SetLastError = true)] public static extern IntPtr wglCreateContext(IntPtr hdc);
    [DllImport("opengl32.dll", SetLastError = true)] public static extern bool wglMakeCurrent(IntPtr hdc, IntPtr hglrc);
    [DllImport("opengl32.dll")] public static extern bool wglDeleteContext(IntPtr hglrc);
    [DllImport("opengl32.dll", CharSet = CharSet.Ansi)] public static extern IntPtr wglGetProcAddress(string name);
    [DllImport("opengl32.dll")] public static extern void glReadPixels(int x, int y, int width, int height, uint format, uint type, void* data);
    [DllImport("opengl32.dll")] public static extern void glReadBuffer(uint mode);
    [DllImport("opengl32.dll")] public static extern void glPixelStorei(uint pname, int param);
    [DllImport("opengl32.dll")] public static extern void glViewport(int x, int y, int width, int height);
    [DllImport("opengl32.dll")] public static extern void glClearColor(float r, float g, float b, float a);
    [DllImport("opengl32.dll")] public static extern void glClear(uint mask);
    [DllImport("opengl32.dll")] public static extern uint glGetError();
    [DllImport("opengl32.dll")] public static extern IntPtr glGetString(uint name);

    public static string GetString(uint name) => Marshal.PtrToStringAnsi(glGetString(name)) ?? "";

    [DllImport("glew32.dll")] public static extern uint glewInit();

    [StructLayout(LayoutKind.Sequential)]
    public struct PixelFormatDescriptor
    {
        public ushort nSize, nVersion;
        public uint dwFlags;
        public byte iPixelType, cColorBits, cRedBits, cRedShift, cGreenBits, cGreenShift, cBlueBits, cBlueShift,
            cAlphaBits, cAlphaShift, cAccumBits, cAccumRedBits, cAccumGreenBits, cAccumBlueBits, cAccumAlphaBits,
            cDepthBits, cStencilBits, cAuxBuffers, iLayerType, bReserved;
        public uint dwLayerMask, dwVisibleMask, dwDamageMask;
    }

    public const uint PFD_DOUBLEBUFFER = 0x1, PFD_DRAW_TO_WINDOW = 0x4, PFD_SUPPORT_OPENGL = 0x20;

    [DllImport("gdi32.dll", SetLastError = true)] public static extern int ChoosePixelFormat(IntPtr hdc, ref PixelFormatDescriptor pfd);
    [DllImport("gdi32.dll", SetLastError = true)] public static extern bool SetPixelFormat(IntPtr hdc, int format, ref PixelFormatDescriptor pfd);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WndClassEx
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    public const uint CS_OWNDC = 0x20;
    public const uint WS_POPUP = 0x80000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
    public const uint WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    public const uint SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] public static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);

    // WGL_ARB_pixel_format / WGL_ARB_pbuffer / WGL_ARB_create_context
    public const int WGL_DRAW_TO_PBUFFER_ARB = 0x202D, WGL_SUPPORT_OPENGL_ARB = 0x2010, WGL_ACCELERATION_ARB = 0x2003,
        WGL_FULL_ACCELERATION_ARB = 0x2027, WGL_PIXEL_TYPE_ARB = 0x2013, WGL_TYPE_RGBA_ARB = 0x202B, WGL_COLOR_BITS_ARB = 0x2014,
        WGL_RED_BITS_ARB = 0x2015, WGL_GREEN_BITS_ARB = 0x2017, WGL_BLUE_BITS_ARB = 0x2019, WGL_ALPHA_BITS_ARB = 0x201B,
        WGL_DEPTH_BITS_ARB = 0x2022, WGL_STENCIL_BITS_ARB = 0x2023, WGL_DOUBLE_BUFFER_ARB = 0x2011;
    public const int WGL_CONTEXT_MAJOR_VERSION_ARB = 0x2091, WGL_CONTEXT_MINOR_VERSION_ARB = 0x2092,
        WGL_CONTEXT_PROFILE_MASK_ARB = 0x9126, WGL_CONTEXT_CORE_PROFILE_BIT_ARB = 0x1;
}
