@echo off
setlocal
cd /d "%~dp0"
set "PYTHONUTF8=1"
set "PYTHONPATH="
if exist ".venv\Scripts\python.exe" goto check
where py >nul 2>&1
if errorlevel 1 goto missing
py -3.12 -m venv .venv
if errorlevel 1 goto missing
:check
set "PY=.venv\Scripts\python.exe"
"%PY%" -I -c "import sys,platform; sys.exit(0 if sys.version_info[:2]==(3,12) and platform.machine().upper()=='AMD64' and sys.maxsize>2**32 else 1)"
if errorlevel 1 goto missing
set "OFFLINE="
if exist "wheelhouse\" set "OFFLINE=--no-index --find-links=wheelhouse"
"%PY%" -I -m pip install %OFFLINE% --disable-pip-version-check --require-hashes --only-binary=:all: -r windows.lock
if errorlevel 1 goto failed
"%PY%" -I -m pip check
if errorlevel 1 goto failed
if /I "%~1"=="--setup" exit /b 0
if not exist "core\publish\Harmony.ConexyHost.dll" (
  echo Canterlot Studio needs the Conexy host. Follow the build instructions in README.md.
  goto failed
)
"%PY%" harmony.py
if errorlevel 1 goto failed
exit /b 0
:missing
echo Install Python 3.12 x64 for Windows with the Python Launcher, then try again.
:failed
if /I not "%~1"=="--setup" pause
exit /b 1
