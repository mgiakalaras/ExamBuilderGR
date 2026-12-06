@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo ==============================================
echo   ExamBuilder GR - Build και εκκίνηση
echo ==============================================
echo.

where dotnet >nul 2>nul
if errorlevel 1 (
  echo Δεν βρέθηκε το .NET SDK. Εγκατάστησε το .NET 8 SDK.
  pause
  exit /b 1
)

echo [1/3] Restore...
dotnet restore ExamBuilderGR.sln
if errorlevel 1 goto :failed

echo.
echo [2/3] Build Release...
dotnet build ExamBuilderGR\ExamBuilderGR.csproj -c Release --no-restore -o dist\run
if errorlevel 1 goto :failed

echo.
echo [3/3] Εκκίνηση εφαρμογής...
start "" "dist\run\ExamBuilderGR.exe"
exit /b 0

:failed
echo.
echo Η μεταγλώττιση απέτυχε. Δες τα μηνύματα παραπάνω.
pause
exit /b 1
