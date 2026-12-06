@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo ==============================================
echo   ExamBuilder GR - Φορητή έκδοση για USB
echo ==============================================
echo.

where dotnet >nul 2>nul
if errorlevel 1 (
  echo Δεν βρέθηκε το .NET SDK. Εγκατάστησε το .NET 8 SDK.
  pause
  exit /b 1
)

set "OUT=dist\USB\ExamBuilderGR"
if exist "%OUT%\ExamBuilderGR.exe" del /q "%OUT%\ExamBuilderGR.exe"

echo Δημιουργία αυτόνομου exe (δεν χρειάζεται εγκατάσταση .NET στον υπολογιστή που θα το τρέξει)...
dotnet publish ExamBuilderGR\ExamBuilderGR.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o "%OUT%"
if errorlevel 1 goto :failed

> "%OUT%\portable.txt" echo Φορητή λειτουργία: όλα τα δεδομένα αποθηκεύονται στον φάκελο Data δίπλα στο ExamBuilderGR.exe. Αν σβήσεις αυτό το αρχείο, η εφαρμογή χρησιμοποιεί τα Έγγραφα του υπολογιστή.

echo.
echo ΕΤΟΙΜΟ. Αντίγραφε ολόκληρο τον φάκελο ExamBuilderGR στο φλασάκι
echo και τρέξε από εκεί το ExamBuilderGR.exe.
start "" explorer "%OUT%\.."
pause
exit /b 0

:failed
echo.
echo Η δημιουργία απέτυχε. Δες τα μηνύματα παραπάνω.
pause
exit /b 1
