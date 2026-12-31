# Lanca uma versao nova:  .\publicar.ps1 1.2.0
param(
    [Parameter(Mandatory = $true)][string]$Versao,
    [string]$Mensagem = ''
)
$ErrorActionPreference = 'Stop'
if ($Versao -notmatch '^\d+\.\d+\.\d+$') { throw 'Use o formato 1.2.0' }
Set-Location $PSScriptRoot
$git = 'git'
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { $git = 'C:\Program Files\Git\cmd\git.exe' }

function Invoke-Git {
    & $git @args
    if ($LASTEXITCODE -ne 0) { throw "git $args falhou" }
}

$projeto = Join-Path $PSScriptRoot 'FreeNorth.csproj'
$texto = [IO.File]::ReadAllText($projeto) -replace '<Version>[^<]+</Version>', "<Version>$Versao</Version>"
[IO.File]::WriteAllText($projeto, $texto)

if (-not $Mensagem) { $Mensagem = "Versao $Versao" }
Invoke-Git add -A
Invoke-Git commit --allow-empty -m $Mensagem
Invoke-Git tag "v$Versao"
Invoke-Git push origin HEAD
Invoke-Git push origin "v$Versao"
"Enviado. O GitHub compila e publica em alguns minutos."
