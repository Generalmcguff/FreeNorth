# Compila o FreeNorthSetup.exe com o csc que ja vem no Windows.
param([string]$Saida = 'saida')
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot -Parent

# O endereco do repositorio tem uma fonte so: o Atualizador do programa.
$fonte = Get-Content (Join-Path $raiz 'Nucleo\Atualizador.cs') -Raw
if ($fonte -notmatch 'Repositorio = "([^"@]+)"') { throw 'Preencha o Repositorio em Nucleo\Atualizador.cs' }
$repo = $Matches[1]

New-Item -ItemType Directory -Force $Saida | Out-Null
$pasta = (Resolve-Path $Saida).Path
$gerado = Join-Path $pasta 'Repo.g.cs'
"namespace FreeNorthInstalador { internal static class Repo { public const string Nome = `"$repo`"; } }" | Set-Content $gerado -Encoding UTF8

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/win32icon:$raiz\FreeNorth.ico" "/win32manifest:$PSScriptRoot\instalador.manifest" "/out:$pasta\FreeNorthSetup.exe" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:Microsoft.CSharp.dll "$PSScriptRoot\Instalador.cs" $gerado
$codigo = $LASTEXITCODE
Remove-Item $gerado
if ($codigo -ne 0) { throw "csc falhou: $codigo" }
"instalador em $pasta\FreeNorthSetup.exe"
