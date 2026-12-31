@echo off
setlocal
pushd "%~dp0"
if exist "C:\msys64\mingw64\bin\g++.exe" set "PATH=C:\msys64\mingw64\bin;%PATH%"
if not exist obj mkdir obj
g++ -O2 -static Compile.cpp -ld3dcompiler_47 -o obj\Compile.exe && obj\Compile.exe > obj\kernels.h && g++ -O2 -static -shared ThermalD3D11.cpp -o "obj\ThermalD3D11.dll"
set "result=%errorlevel%"
popd
exit /b %result%
