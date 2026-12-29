@echo off
setlocal
pushd "%~dp0" || exit /b 1
call :build "%~1"
set "rc=%errorlevel%"
popd
exit /b %rc%

:build
set "sdk=%ProgramFiles(x86)%\Windows Kits\10"
set "ver="
for /f "delims=" %%v in ('dir /b /ad /o-n "%sdk%\bin\10.*"') do (
 if not defined ver if exist "%sdk%\bin\%%v\x64\fxc.exe" if exist "%sdk%\UnionMetadata\%%v\Windows.winmd" set "ver=%%v"
)
if not defined ver (
 echo Install the Windows SDK with x64 fxc.exe and Windows.winmd.
 exit /b 1
)
set "fx=%sdk%\bin\%ver%\x64\fxc.exe"
set "net=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if /i "%~1"=="test" (
 "%net%\csc.exe" /nologo /target:exe /codepage:65001 /out:TestMeter.exe Latency.cs tests\TestMeter.cs || exit /b 1
 TestMeter.exe || exit /b 1
 exit /b 0
)
set "refs=/r:%net%\System.Runtime.WindowsRuntime.dll /r:%net%\System.Runtime.dll /r:%net%\System.Runtime.InteropServices.WindowsRuntime.dll"
"%fx%" /nologo /O3 /T vs_5_0 /E Vertex /Fo Vertex.bin Flow.hlsl || exit /b 1
set "res=/resource:Vertex.bin,Vertex"
for %%S in (Copy Luma Estimate Refine Middle Scene Consensus Edge Reduce Detail Stabilize UsbColor) do (
 "%fx%" /nologo /O3 /T ps_5_0 /E %%S /Fo %%S.bin Flow.hlsl || exit /b 1
 call set "res=%%res%% /resource:%%S.bin,%%S"
)
set "compiler="
for /f "tokens=1,2 delims=[]" %%a in ('dotnet --list-sdks') do for /f %%v in ("%%a") do if exist "%%b\%%v\Roslyn\bincore\csc.dll" set "compiler=%%b\%%v\Roslyn\bincore\csc.dll"
if not defined compiler (
 echo Install the .NET SDK and make sure dotnet is on PATH.
 exit /b 1
)
dotnet "%compiler%" /nostdlib /r:%net%\mscorlib.dll /r:%net%\System.dll /r:%net%\System.Core.dll /r:%net%\System.Drawing.dll /r:%net%\System.Windows.Forms.dll /nologo /unsafe /optimize+ /platform:x64 /target:winexe /out:Xbox60.exe /codepage:65001 %refs% /r:"%sdk%\UnionMetadata\%ver%\Windows.winmd" %res% *.cs
exit /b %errorlevel%
