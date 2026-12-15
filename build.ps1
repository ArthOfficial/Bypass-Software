param([string]$OutputPath = (Join-Path $PSScriptRoot 'Bypass-Software.exe'))

$ErrorActionPreference = 'Stop'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework 4.x C# compiler is required to build Bypass Software.'
}

$source = Join-Path $PSScriptRoot 'src'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$arguments = @(
    '/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', '/warnaserror+',
    "/out:$output",
    "/win32manifest:$source\app.manifest",
    "/resource:$source\viewer.html,BypassSoftware.Viewer.html",
    "/resource:$source\chatgpt-mark.png,BypassSoftware.ChatGptMark.png",
    '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll',
    '/reference:System.Net.Http.dll', '/reference:System.Security.dll', '/reference:System.Web.Extensions.dll'
)
$arguments += (Get-ChildItem -LiteralPath $source -Filter '*.cs' -File).FullName
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }
Write-Output $output
