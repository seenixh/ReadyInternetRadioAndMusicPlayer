@echo off
rem Builds libprojectM 4 (the Milkdrop-compatible visualizer) for Windows x64 and copies the DLLs into the app.
rem Needs Visual Studio (Build Tools) 2022 or later with the C++ workload, which includes CMake and Ninja.
rem Sources: third_party\projectm-src (libprojectM-4.1.8.tar.gz from github.com/projectM-visualizer/projectm/releases)
rem          third_party\glew\glew-2.2.0 (glew-2.2.0-win32.zip from github.com/nigels-com/glew/releases)
setlocal
set ROOT=%~dp0..
set TP=%ROOT%\third_party
set OUT=%ROOT%\src\InternetRadio\native\x64

for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VS=%%i
if not defined VS (
  echo Visual Studio with the C++ tools was not found.
  exit /b 1
)
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1

cmake -G Ninja -S "%TP%\projectm-src" -B "%TP%\projectm-build" ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DBUILD_SHARED_LIBS=ON ^
  -DENABLE_PLAYLIST=ON ^
  -DENABLE_DEBUG_POSTFIX=OFF ^
  -DBUILD_TESTING=OFF ^
  -DGLEW_ROOT="%TP%\glew\glew-2.2.0" ^
  -DCMAKE_INSTALL_PREFIX="%TP%\projectm-install" || exit /b 1
cmake --build "%TP%\projectm-build" --config Release || exit /b 1
cmake --install "%TP%\projectm-build" --config Release || exit /b 1

if not exist "%OUT%" mkdir "%OUT%"
copy /y "%TP%\projectm-install\bin\projectM-4.dll" "%OUT%\" >nul || exit /b 1
copy /y "%TP%\projectm-install\bin\projectM-4-playlist.dll" "%OUT%\" >nul || exit /b 1
copy /y "%TP%\glew\glew-2.2.0\bin\Release\x64\glew32.dll" "%OUT%\" >nul || exit /b 1
echo Built projectM into %OUT%
