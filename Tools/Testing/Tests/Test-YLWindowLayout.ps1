#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param([Parameter(Mandatory)][string] $TemporaryRoot)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../Common/Workspace.ps1')
. (Join-Path $PSScriptRoot '../Common/WindowLayout.ps1')

$root = Get-YLTestPath $TemporaryRoot
if (-not [IO.Directory]::Exists($root)) { throw 'TemporaryRoot must exist.' }
$sandbox = Join-Path $root ('yl-layout-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $sandbox
$project = Join-Path $sandbox 'Host'
$preferences = Join-Path $sandbox 'Preferences'
$local = Join-Path $project 'UserSettings/Layouts'
$busy = $false

# 只操作模拟文件，不查询真实偏好或进程。
function Get-YLWindowLayoutDirectory { return $preferences }
function Get-CimInstance { if ($busy) { [pscustomobject]@{ ProcessId = 1 } } }
function Save-LayoutPair([string] $Text) {
    # 瞬时模拟写入可能与快照落在同一文件系统时钟刻度。显式模拟一次退出的写入时间。
    $exit = [datetime]::UtcNow
    foreach ($file in $globalFile, $hostFile) {
        [IO.File]::WriteAllText($file, $Text)
        [IO.File]::SetLastWriteTimeUtc($file, $exit)
    }
}
function Assert-LayoutRejected([scriptblock] $Action, [string] $Reason) {
    try { $null = & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        return
    }
    throw "Expected layout rejection: $Reason"
}

try {
    $null = [IO.Directory]::CreateDirectory($preferences)
    $null = [IO.Directory]::CreateDirectory($local)
    foreach ($version in '6000.3.27f1', '2022.3.62f3', '2022.3.62f3c1') {
        $name = 'default-' + $version.Split('.')[0] + '.dwlt'
        $globalFile = Join-Path $preferences $name
        $hostFile = Join-Path $local $name
        [IO.File]::WriteAllText($globalFile, 'prior')
        $snapshot = Get-YLWindowLayoutSnapshot -Project $project -Version $version
        if ((Restore-YLWindowLayout $snapshot) -cne 'Unchanged') { throw 'An unchanged layout required restoration.' }
        foreach ($content in 'a', 'a longer layout') {
            $snapshot = Get-YLWindowLayoutSnapshot $project $version
            Save-LayoutPair $content
            if ((Restore-YLWindowLayout $snapshot) -cne 'Restored' -or [IO.File]::ReadAllText($globalFile) -cne 'prior') {
                throw "Failed to restore $version layout."
            }
        }
    }
    Assert-LayoutRejected { Get-YLWindowLayoutSnapshot $project 'unknown' } 'unsupported'
    foreach ($fault in 'different', 'stale', 'staleShared', 'skew', 'concurrent', 'hardlink') {
        [IO.File]::WriteAllText($globalFile, 'prior')
        $snapshot = Get-YLWindowLayoutSnapshot $project $version
        Save-LayoutPair 'host'
        $reason = 'attribute'
        switch ($fault) {
            different {
                [IO.File]::WriteAllText($hostFile, 'another host')
                [IO.File]::SetLastWriteTimeUtc($hostFile, [IO.File]::GetLastWriteTimeUtc($globalFile))
            }
            stale { [IO.File]::SetLastWriteTimeUtc($hostFile, [datetime]::UtcNow.AddMinutes(-1)) }
            staleShared { [IO.File]::SetLastWriteTimeUtc($globalFile, [datetime]::UtcNow.AddMinutes(-1)) }
            skew {
                $snapshot.start = [datetime]::UtcNow.AddMinutes(-1)
                [IO.File]::SetLastWriteTimeUtc($hostFile, [datetime]::UtcNow.AddSeconds(-10))
            }
            concurrent {
                $busy = $true
                $reason = 'editor'
                Assert-LayoutRejected { Get-YLWindowLayoutSnapshot $project $version } $reason
            }
            hardlink {
                $null = New-Item -ItemType HardLink -Path (Join-Path $sandbox 'alias') -Target $globalFile
                $reason = 'link'
            }
        }
        Assert-LayoutRejected { Restore-YLWindowLayout $snapshot } $reason
        if ([IO.File]::ReadAllText($globalFile) -cne 'host') { throw "An unverified layout was overwritten: $fault" }
        $busy = $false
    }
    $linked = Join-Path $sandbox 'linked'
    $null = New-Item -ItemType Junction -Path $linked -Target $preferences
    try {
        $preferences = $linked
        Assert-LayoutRejected { Get-YLWindowLayoutSnapshot $project $version } 'Linked paths'
    } finally { [IO.Directory]::Delete($linked) }
    'PASS: Window layout restoration, unchanged bytes, attribution, version, concurrency and link guards.'
} finally {
    if ((Get-YLTestPath $sandbox) -cne $sandbox -or [IO.Path]::GetDirectoryName($sandbox) -cne $root) { throw 'Invalid layout sandbox.' }
    [IO.Directory]::Delete($sandbox, $true)
}
