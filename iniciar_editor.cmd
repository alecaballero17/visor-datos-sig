@echo off
title SIG Vector Studio
cd /d "%~dp0"
echo Iniciando SIG Vector Studio...
if exist ".venv\Scripts\python.exe" (
    ".venv\Scripts\python.exe" sig_vector_studio\main.py
) else (
    python sig_vector_studio\main.py
)
if %ERRORLEVEL% NEQ 0 (
    echo.
    echo Error al iniciar la aplicacion.
    pause
)
