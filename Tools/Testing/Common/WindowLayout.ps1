#requires -Version 7.6
#requires -PSEdition Core

function Get-YLWindowLayoutDirectory {
    return Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Unity/Editor-5.x/Preferences/Layouts/current'
}

function Assert-YLWindowEditorClosed {
    if (Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" -Property ProcessId -ErrorAction Stop) {
        throw 'A Unity Editor is active. Cannot attribute the shared layout.'
    }
}

function Open-YLWindowLayout([string] $Path, [IO.FileAccess] $Access) {
    $path = Get-YLTestPath $Path
    $stream = [IO.File]::Open($path, 'Open', $Access, 'None')
    try {
        if ((Get-Item -LiteralPath $path -Force -ErrorAction Stop).LinkType) { throw 'Linked layout files are refused.' }
        if (-not $stream.Length) { throw 'Empty layout files are refused.' }
        return $stream
    } catch { $stream.Dispose(); throw }
}

function Read-YLWindowLayout([IO.FileStream] $Stream) {
    $Stream.Position = 0
    $bytes = [byte[]]::new($Stream.Length)
    $Stream.ReadExactly($bytes, 0, $bytes.Length)
    return ,$bytes
}

# 调用方已核验宿主并持有租约。独立桌面仍与用户共享本版本的默认布局。
function Get-YLWindowLayoutSnapshot([string] $Project, [string] $Version) {
    if ($Version -cnotin '6000.3.27f1', '2022.3.62f3', '2022.3.62f3c1') { throw 'Unsupported Editor layout version.' }
    $project = Get-YLTestPath $Project
    if (-not [IO.Directory]::Exists($project)) { throw 'Missing window test project.' }
    $name = 'default-' + $Version.Split('.')[0] + '.dwlt'
    Assert-YLWindowEditorClosed
    $stream = Open-YLWindowLayout (Join-Path (Get-YLWindowLayoutDirectory) $name) Read
    try {
        $prior = Read-YLWindowLayout $stream
        return @{ project = $project; name = $name; prior = $prior; start = [datetime]::UtcNow }
    } finally { $stream.Dispose() }
}

function Restore-YLWindowLayout([hashtable] $Snapshot) {
    if (-not $Snapshot.prior.Length -or $Snapshot.name -cnotin 'default-6000.dwlt', 'default-2022.dwlt') {
        throw 'Invalid window layout snapshot.'
    }
    $shared = $local = $null
    try {
        Assert-YLWindowEditorClosed
        $shared = Open-YLWindowLayout (Join-Path (Get-YLWindowLayoutDirectory) $Snapshot.name) ReadWrite
        $current = Read-YLWindowLayout $shared
        if ([Linq.Enumerable]::SequenceEqual[byte]($current, $Snapshot.prior)) { return 'Unchanged' }

        # 两份文件都应来自本次退出。独占持有两端直到写回并读验完成。
        $local = Open-YLWindowLayout (Join-Path $Snapshot.project "UserSettings/Layouts/$($Snapshot.name)") Read
        $written = [IO.File]::GetLastWriteTimeUtc($shared.SafeFileHandle)
        $saved = [IO.File]::GetLastWriteTimeUtc($local.SafeFileHandle)
        if ($saved -lt $Snapshot.start -or $written -lt $Snapshot.start -or [math]::Abs(($saved - $written).TotalSeconds) -gt 5 -or
            -not [Linq.Enumerable]::SequenceEqual[byte]($current, (Read-YLWindowLayout $local))) {
            throw 'Cannot attribute the shared layout to this test host. Refusing to overwrite it.'
        }
        Assert-YLWindowEditorClosed
        $shared.Position = 0
        $shared.Write($Snapshot.prior, 0, $Snapshot.prior.Length)
        $shared.SetLength($Snapshot.prior.Length)
        $shared.Flush($true)
        if (-not [Linq.Enumerable]::SequenceEqual[byte]((Read-YLWindowLayout $shared), $Snapshot.prior)) {
            throw 'Restored window layout failed readback verification.'
        }
        return 'Restored'
    } finally {
        if ($local) { $local.Dispose() }
        if ($shared) { $shared.Dispose() }
        [Array]::Clear($Snapshot.prior)
        $Snapshot.prior = $null
    }
}
