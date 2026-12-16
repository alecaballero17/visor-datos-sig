# Launcher for SIG Vector Studio in PowerShell
Set-Location -Path $PSScriptRoot
Write-Host "Iniciando SIG Vector Studio..." -ForegroundColor Cyan
$venvPython = Join-Path $PSScriptRoot ".venv\Scripts\python.exe"
if (Test-Path $venvPython) {
    & $venvPython "$PSScriptRoot\sig_vector_studio\main.py"
} else {
    python "$PSScriptRoot\sig_vector_studio\main.py"
}
if ($LASTEXITCODE -ne 0) {
    Write-Host "Error al ejecutar la aplicacion." -ForegroundColor Red
}
