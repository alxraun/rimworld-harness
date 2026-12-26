# parents: @.frostline/graph/m-distribution.xml
<#
.SYNOPSIS
Install or update RimWorldHarness from GitHub Releases (Windows x64).

.DESCRIPTION
Needs Windows PowerShell 5.1 or PowerShell 7 and nothing else: no Python, Git,
GitHub CLI or .NET SDK. Re-running updates RWH; -Version with an older tag
downgrades. The download is verified with SHA-256 before it is ever executed and
replaces the previous binary only after it reports the expected version.
Only the user PATH is touched; no administrator rights, no Execution Policy change.

.EXAMPLE
irm https://raw.githubusercontent.com/alxraun/rimworld-harness/main/scripts/install.ps1 | iex
.EXAMPLE
.\install.ps1 -Version v0.1.0
.EXAMPLE
.\install.ps1 -InstallDir 'D:\Tools\Rwh'
.EXAMPLE
.\install.ps1 -Uninstall

Exit codes when run as a file: 0 success, 1 failure, 2 invalid arguments.
#>
param(
    [string]$Version = '',
    [string]$InstallDir = '',
    [string]$Repo = '',
    [switch]$NoPathUpdate,
    [switch]$Uninstall,
    [switch]$Help
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'      # Invoke-WebRequest is far slower with the progress bar
if ($PSVersionTable.PSVersion.Major -le 5) {   # GitHub requires TLS 1.2; Windows PowerShell 5.1 may not offer it by default
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
}
$UserAgent = 'rwh-install'

function Stop-Install([string]$Message, [int]$Code = 1) {
    [Console]::Error.WriteLine("error: $Message")
    if ($PSCommandPath) { exit $Code }
    throw $Message    # piped through iex: stop without closing the user's shell
}
function Say([string]$Text) { Write-Host $Text }
function Stage([string]$Label) { Write-Host ("{0,-26} " -f $Label) -NoNewline }

try {
    if ($Help) {
        Say 'usage: .\install.ps1 [-Version VERSION] [-InstallDir DIR] [-Repo OWNER/NAME] [-NoPathUpdate] [-Uninstall] [-Help]'
        Say ''
        Say '  -Version VERSION   release tag to install (v0.1.0 or 0.1.0); default: latest stable'
        Say '  -InstallDir DIR    target directory, default %LOCALAPPDATA%\Programs\Rwh'
        Say '  -Repo OWNER/NAME   GitHub repository, default $env:RWH_REPO or alxraun/rimworld-harness'
        Say '  -Uninstall         remove the binary, the user PATH entry and the directory if empty'
        Say '  -NoPathUpdate      leave the user PATH unchanged; run rwh by its full path'
        Say '  -Help              this text'
        Say ''
        Say 'Re-running the installer updates RWH; an older -Version downgrades.'
        Say 'GITHUB_TOKEN (or GH_TOKEN) gives access to a private repository.'
        return
    }
    if ([System.Environment]::OSVersion.Platform -ne 'Win32NT') { Stop-Install 'install.ps1 targets Windows; use install.sh on Linux and macOS' }
    # 32-bit PowerShell on 64-bit Windows reports x86 for itself and the real OS architecture here.
    $arch = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    if ($arch -ne 'AMD64') { Stop-Install "unsupported architecture '$arch': RWH ships Windows x64 only" }
    if (-not $Repo) { $Repo = if ($env:RWH_REPO) { $env:RWH_REPO } else { 'alxraun/rimworld-harness' } }
    # \A/\z so a trailing newline cannot satisfy the pattern; '.' and '..' are not
    # valid OWNER or NAME parts.
    if ($Repo -cnotmatch '\A[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z') { Stop-Install "invalid repository '$Repo' (expected OWNER/NAME: ASCII letters, digits, '.', '_' or '-')" 2 }
    foreach ($part in @($Repo.Split('/'))) {
        if ($part -eq '.' -or $part -eq '..') { Stop-Install "invalid repository '$Repo' (OWNER and NAME cannot be '.' or '..')" 2 }
    }
    if (-not $InstallDir) {
        if (-not $env:LOCALAPPDATA) { Stop-Install 'LOCALAPPDATA is not set; pass -InstallDir' }
        $InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\Rwh'
    }

    # ---------------------------------------------------------------- uninstall
    # Removes only what the installer created: the binary, the user PATH entry
    # and, when the directory becomes empty, the directory itself. Projects
    # (.rwh\) and Steam sessions stay.
    if ($Uninstall) {
        if ($Version) { Stop-Install '-Uninstall takes no -Version' 2 }
        if (-not (Test-Path -LiteralPath $InstallDir)) {
            Say "No RimWorldHarness installation found in $InstallDir"
            return
        }
        Stage 'Removing'
        foreach ($name in 'rwh.exe', 'rwh.exe.old') {
            $file = Join-Path $InstallDir $name
            if (Test-Path -LiteralPath $file) {
                try { Remove-Item -LiteralPath $file -Force -ErrorAction Stop }
                catch { Write-Host 'FAIL'; Stop-Install "cannot remove $file ($($_.Exception.Message)). Run 'rwh stop' and close running RimWorldHarness processes." }
            }
        }
        Write-Host 'OK'
        # The registry edit preserves the value kind and %VAR% entries (see install below).
        $userPath = ''
        if (-not $NoPathUpdate) {
            $key = Get-Item 'HKCU:\Environment'
            $userPath = [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
        }
        if ($userPath) {
            $kind = 'ExpandString'
            try { $kind = $key.GetValueKind('Path') } catch { }
            $kept = @($userPath -split ';' | Where-Object { $_ -and $_.TrimEnd('\') -ine $InstallDir.TrimEnd('\') })
            if ($kept.Count -lt @($userPath -split ';' | Where-Object { $_ }).Count) {
                Set-ItemProperty -Path 'HKCU:\Environment' -Name 'Path' -Value ($kept -join ';') -Type $kind
                if (-not ('Rwh.Install.Native' -as [type])) {
                    Add-Type -Namespace Rwh.Install -Name Native -MemberDefinition '[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);'
                }
                $result = [UIntPtr]::Zero
                [void][Rwh.Install.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
                Say "note: removed $InstallDir from the user PATH. Open a new terminal for it to take effect."
            }
        }
        if (-not (Get-ChildItem -LiteralPath $InstallDir -Force)) { Remove-Item -LiteralPath $InstallDir -Force }
        Say ''
        Say 'Removed RimWorldHarness.'
        Say 'Project directories (.rwh\) were left untouched.'
        return
    }
    $headers = @{}
    $token = if ($env:GITHUB_TOKEN) { $env:GITHUB_TOKEN } else { $env:GH_TOKEN }
    if ($token) { $headers['Authorization'] = "Bearer $token" }

    # ---------------------------------------------------------------- version
    $asset = 'rwh-win-x64.exe'
    if (-not $Version) {
        try {
            $latest = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/latest" -Headers $headers -UserAgent $UserAgent
            $tag = $latest.tag_name
        } catch { Stop-Install "cannot find the latest release of ${Repo}: $($_.Exception.Message)" }
        if (-not $tag) { Stop-Install "no stable release found at https://github.com/$Repo/releases" }
    } else {
        $tag = if ($Version.StartsWith('v')) { $Version } else { "v$Version" }
    }
    # Same SemVer subset as release.py (no build metadata).
    $number = '(0|[1-9][0-9]*)'
    $ident = "($number|[0-9]*[A-Za-z-][0-9A-Za-z-]*)"
    $semver = "\Av$number[.]$number[.]$number(-$ident([.]$ident)*)?\z"
    if ($tag -cnotmatch $semver) { Stop-Install "'$tag' is not a release version (expected vMAJOR.MINOR.PATCH or vMAJOR.MINOR.PATCH-PRERELEASE)" 2 }
    $want = $tag.Substring(1)

    # ---------------------------------------------------------------- download
    # The temporary directory lives on the target volume so that the final move is a
    # rename; it is removed on every exit path, together with the target directory
    # when this run created it and nothing was installed.
    $created = -not (Test-Path -LiteralPath $InstallDir)
    if ($created) { New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null }
    $target = Join-Path $InstallDir 'rwh.exe'
    $tmp = Join-Path $InstallDir ('.rwh-install.' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Path $tmp -Force | Out-Null
    $exe = Join-Path $tmp 'rwh.exe'
    $sums = Join-Path $tmp 'checksums.txt'
    $base = "https://github.com/$Repo/releases/download/$tag"

    try {
        Say "Installing RimWorldHarness $tag"
        Say ''
        Say ('Platform      win-x64')
        Say "Location      $target"
        Say ''
        Stage 'Downloading'
        try {
            Invoke-WebRequest -Uri "$base/$asset" -OutFile $exe -UseBasicParsing -Headers $headers -UserAgent $UserAgent
            Invoke-WebRequest -Uri "$base/checksums.txt" -OutFile $sums -UseBasicParsing -Headers $headers -UserAgent $UserAgent
        } catch { Write-Host 'FAIL'; Stop-Install "download failed: $($_.Exception.Message)" }
        Write-Host 'OK'

        # ---------------------------------------------------------------- verify
        Stage 'Verifying'
        $expected = $null
        foreach ($line in Get-Content -LiteralPath $sums) {
            $parts = $line -split '\s+'
            if ($parts.Length -ge 2 -and $parts[1] -eq $asset) { $expected = $parts[0].ToLowerInvariant(); break }
        }
        if (-not $expected) { Write-Host 'FAIL'; Stop-Install "checksums.txt has no entry for $asset" }
        $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash.ToLowerInvariant()
        if ($actual -ne $expected) {
            Write-Host 'FAIL'
            Stop-Install "SHA-256 mismatch for ${asset}: expected $expected, got $actual. Nothing was installed."
        }
        Write-Host 'OK'

        # ---------------------------------------------------------------- install
        Stage 'Installing'
        try { Unblock-File -LiteralPath $exe -ErrorAction Stop } catch { }   # drop the download mark; the hash was verified
        # A native command writing to stderr must not become a terminating error here.
        $preference = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        try { $reported = (& $exe --version 2>&1 | Out-String).Trim(); $rc = $LASTEXITCODE } finally { $ErrorActionPreference = $preference }
        if ($rc -ne 0 -or -not ($reported -eq $want -or $reported.StartsWith("$want+"))) {
            Write-Host 'FAIL'
            Stop-Install "rwh --version reported '$reported' (exit $rc), expected $want. The previous installation is unchanged."
        }
        if ((Test-Path -LiteralPath $target) -and (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash.ToLowerInvariant() -eq $expected) {
            $created = $false
            Write-Host 'OK'
            Say ''
            Say "RimWorldHarness $tag is already installed."
            return
        }
        # A running rwh.exe cannot be overwritten but can be renamed: move it aside,
        # rename the new file into place, then drop the old copy (left behind while
        # an older rwh process is still running and removed by the next install).
        $old = Join-Path $InstallDir 'rwh.exe.old'
        Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue
        try {
            if (Test-Path -LiteralPath $target) { Move-Item -LiteralPath $target -Destination $old -Force }
            Move-Item -LiteralPath $exe -Destination $target -Force
        } catch {
            if ((Test-Path -LiteralPath $old) -and -not (Test-Path -LiteralPath $target)) { Move-Item -LiteralPath $old -Destination $target -Force }
            Write-Host 'FAIL'
            Stop-Install "cannot replace $target ($($_.Exception.Message)). Run 'rwh stop' and close running RimWorldHarness processes; the previous installation is unchanged."
        }
        $created = $false
        Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue
        Write-Host 'OK'
        Say ''
        Say "Installed RimWorldHarness $tag"

        # ---------------------------------------------------------------- user PATH
        # Registry edit with the value kind preserved; [Environment]::SetEnvironmentVariable
        # would expand %VAR% entries of the user PATH into literal paths.
        $key = Get-Item 'HKCU:\Environment'
        $userPath = [string]$key.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
        $entries = @($userPath -split ';' | Where-Object { $_ })
        if (-not ($entries | Where-Object { $_.TrimEnd('\') -ieq $InstallDir.TrimEnd('\') })) {
            if ($NoPathUpdate) {
                Say ''
                Say "note: $InstallDir is not on PATH; run rwh by its full path: $target"
                return
            }
            $kind = 'ExpandString'
            try { if ($userPath) { $kind = $key.GetValueKind('Path') } } catch { }
            $newPath = if ($userPath) { $userPath.TrimEnd(';') + ';' + $InstallDir } else { $InstallDir }
            Set-ItemProperty -Path 'HKCU:\Environment' -Name 'Path' -Value $newPath -Type $kind
            if (-not ('Rwh.Install.Native' -as [type])) {
                Add-Type -Namespace Rwh.Install -Name Native -MemberDefinition '[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);'
            }
            $result = [UIntPtr]::Zero
            [void][Rwh.Install.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
            Say ''
            Say "note: added $InstallDir to the user PATH. Open a new terminal for it to take effect."
        }
    } finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
        if ($created -and (Test-Path -LiteralPath $InstallDir) -and -not (Get-ChildItem -LiteralPath $InstallDir -Force)) {
            Remove-Item -LiteralPath $InstallDir -Force -ErrorAction SilentlyContinue
        }
    }
} catch {
    if ($PSCommandPath) { [Console]::Error.WriteLine("error: $($_.Exception.Message)"); exit 1 }
    throw
}
