@echo off
rem Build lai PdfToWord.exe (giao dien WPF) va dat canh backend.py.
rem Can .NET 10 SDK. Chay: nhap dup file nay, hoac go build-exe trong terminal.
setlocal
cd /d "%~dp0"
dotnet publish wpf\PdfToWord -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o wpf\publish -nologo
if errorlevel 1 (
    echo.
    echo Build that bai.
    pause
    exit /b 1
)
copy /y wpf\publish\PdfToWord.exe PdfToWord.exe >nul
if errorlevel 1 (
    echo.
    echo Khong ghi duoc PdfToWord.exe - app dang mo? Dong PdfToWord roi chay lai build-exe.cmd.
    rmdir /s /q wpf\publish
    pause
    exit /b 1
)
rmdir /s /q wpf\publish
echo.
echo Da tao PdfToWord.exe
