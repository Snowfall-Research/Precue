param(
    [Parameter(Mandatory = $true)]
    [string]$Executable
)

$ErrorActionPreference = 'Stop'
$executablePath = (Resolve-Path -LiteralPath $Executable).ProviderPath
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$tempDir = Join-Path ([IO.Path]::GetTempPath()) ('Precue-smoke-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($tempDir) | Out-Null

function Write-Bytes([string]$Name, [byte[]]$Bytes) {
    [IO.File]::WriteAllBytes((Join-Path $tempDir $Name), $Bytes)
}

function New-Container([byte[]]$Events) {
    $stream = New-Object IO.MemoryStream
    $writer = New-Object IO.BinaryWriter($stream)
    try {
        $writer.Write([Text.Encoding]::ASCII.GetBytes('FLhd'))
        $writer.Write([uint32]6)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]96)
        $writer.Write([Text.Encoding]::ASCII.GetBytes('FLdt'))
        $writer.Write([uint32]$Events.Length)
        $writer.Write($Events)
        return ,$stream.ToArray()
    } finally { $writer.Dispose(); $stream.Dispose() }
}

function New-Dib {
    $stream = New-Object IO.MemoryStream
    $writer = New-Object IO.BinaryWriter($stream)
    try {
        $writer.Write([uint32]40)  # BITMAPINFOHEADER
        $writer.Write([int32]1)
        $writer.Write([int32]1)
        $writer.Write([uint16]1)
        $writer.Write([uint16]24)
        $writer.Write([uint32]0)
        $writer.Write([uint32]4)
        $writer.Write([int32]0)
        $writer.Write([int32]0)
        $writer.Write([uint32]0)
        $writer.Write([uint32]0)
        $writer.Write([byte[]](0, 0, 0, 0)) # one padded black pixel
        return ,$stream.ToArray()
    } finally { $writer.Dispose(); $stream.Dispose() }
}

function New-Bmp([byte[]]$Dib) {
    $stream = New-Object IO.MemoryStream
    $writer = New-Object IO.BinaryWriter($stream)
    try {
        $writer.Write([Text.Encoding]::ASCII.GetBytes('BM'))
        $writer.Write([uint32](14 + $Dib.Length))
        $writer.Write([uint32]0)
        $writer.Write([uint32]54)
        $writer.Write($Dib)
        return ,$stream.ToArray()
    } finally { $writer.Dispose(); $stream.Dispose() }
}

function New-BoundaryFixture([byte[]]$Dib) {
    $bitmap = New-Bmp $Dib
    $bitmap[6] = 1  # ordinary inconsistent reserved metadata
    $padding = 65535
    $stateSize = $padding + $bitmap.Length
    $event = New-Object 'System.Collections.Generic.List[byte]'
    $event.Add(213)
    $size = $stateSize
    while ($size -ge 128) {
        $event.Add([byte](($size -band 127) -bor 128))
        $size = $size -shr 7
    }
    $event.Add([byte]$size)
    $event.AddRange((New-Object byte[] $padding))
    $event.AddRange($bitmap)
    return ,(New-Container $event.ToArray())
}

function New-Zip([string]$Name, [string[]]$Entries) {
    $path = Join-Path $tempDir $Name
    $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entryName in $Entries) {
            $entry = $archive.CreateEntry($entryName, [IO.Compression.CompressionLevel]::NoCompression)
            $output = $entry.Open()
            try {
                $bytes = [IO.File]::ReadAllBytes((Join-Path $tempDir $entryName))
                $output.Write($bytes, 0, $bytes.Length)
            } finally { $output.Dispose() }
        }
    } finally { $archive.Dispose() }
}

function Alter-EntryChecksum([string]$Name) {
    $path = Join-Path $tempDir $Name
    $bytes = [IO.File]::ReadAllBytes($path)
    $end = $bytes.Length - 22
    if ([BitConverter]::ToUInt32($bytes, $end) -ne 0x06054b50) { throw 'Unexpected ZIP end record' }
    $central = [int][BitConverter]::ToUInt32($bytes, $end + 16)
    if ([BitConverter]::ToUInt32($bytes, $central) -ne 0x02014b50) { throw 'Unexpected ZIP central directory' }
    # Change the stored checksum while leaving the benign entry intact.
    $bytes[$central + 16] = $bytes[$central + 16] -bxor 1
    [IO.File]::WriteAllBytes($path, $bytes)
}

$script:failures = 0
function Test-Scan([string]$Name, [int]$ExpectedCode, [string]$ExpectedText) {
    $path = Join-Path $tempDir $Name
    $output = (& $executablePath --check $path | Out-String).Trim()
    $code = $LASTEXITCODE
    if ($code -ne $ExpectedCode -or $output -notmatch [regex]::Escape($ExpectedText)) {
        $script:failures++
        Write-Host "FAIL $Name : expected exit $ExpectedCode and '$ExpectedText'; got exit $code and '$output'"
    } else {
        Write-Host "PASS $Name : exit $code, $ExpectedText"
    }
}

try {
    $events = [byte[]](1, 42, 64, 1, 0, 128, 1, 0, 0, 0, 192, 3, 65, 66, 67)
    $container = New-Container $events
    $dib = New-Dib
    Write-Bytes 'valid.flp' $container
    Write-Bytes 'valid.fst' $container
    Write-Bytes 'valid.dib' $dib
    Write-Bytes 'valid.bmp' (New-Bmp $dib)
    Write-Bytes 'truncated.dib' ([byte[]](40, 0, 0, 0, 1, 0, 0, 0))
    $withoutPixels = [byte[]]$dib[0..39]
    Write-Bytes 'missing-pixels.dib' $withoutPixels
    Write-Bytes 'missing-pixels.bmp' (New-Bmp $withoutPixels)
    Write-Bytes 'packed-dib.fst' (New-Container ([byte[]](@(213, $dib.Length) + $dib)))
    Write-Bytes 'packed-dib-short.fst' (New-Container ([byte[]](@(213, $withoutPixels.Length) + $withoutPixels)))
    Write-Bytes 'bitmap-crosses-buffer.flp' (New-BoundaryFixture $dib)
    Write-Bytes 'malformed.flp' ([byte[]](70, 76, 104, 100))
    Write-Bytes 'malformed.fst' ([byte[]](70, 76, 104, 100))
    Write-Bytes 'truncated-record.flp' (New-Container ([byte[]](192, 128)))
    Write-Bytes 'extended.fst' (New-Container ([byte[]](172, 1, 0, 0, 0, 42)))
    Write-Bytes 'truncated-extended.flp' (New-Container ([byte[]](172, 1, 0)))
    Write-Bytes 'unsupported-extended.flp' (New-Container ([byte[]](172, 1, 0, 0, 16)))
    Write-Bytes 'notes.txt' ([Text.Encoding]::UTF8.GetBytes('ordinary text'))
    New-Zip 'mixed.zip' @('valid.flp', 'valid.fst', 'valid.bmp', 'valid.dib', 'notes.txt')
    New-Zip 'empty.zip' @()
    New-Zip 'unsupported.zip' @('notes.txt')
    New-Zip 'inner.zip' @('valid.flp')
    New-Zip 'nested.zip' @('valid.flp', 'inner.zip')
    New-Zip 'checksum.zip' @('valid.bmp')
    Alter-EntryChecksum 'checksum.zip'
    New-Zip 'finding-and-incomplete.zip' @('truncated.dib')
    Alter-EntryChecksum 'finding-and-incomplete.zip'

    foreach ($name in @('valid.flp', 'valid.fst', 'valid.bmp', 'valid.dib', 'packed-dib.fst', 'extended.fst', 'mixed.zip')) {
        Test-Scan $name 0 'No matching indicator found'
    }
    Test-Scan 'truncated.dib' 1 'Bitmap header inconsistency'
    foreach ($name in @('missing-pixels.dib', 'missing-pixels.bmp', 'packed-dib-short.fst')) {
        Test-Scan $name 1 'row padding exceed'
    }
    Test-Scan 'bitmap-crosses-buffer.flp' 1 'Bitmap header inconsistency'
    foreach ($name in @('malformed.flp', 'malformed.fst', 'truncated-record.flp', 'truncated-extended.flp',
            'unsupported-extended.flp', 'nested.zip', 'checksum.zip')) {
        Test-Scan $name 2 'Scan incomplete'
    }
    foreach ($name in @('empty.zip', 'unsupported.zip')) {
        Test-Scan $name 3 'No supported files in this ZIP'
    }
    Test-Scan 'checksum.zip' 2 'checksum does not match'
    Test-Scan 'finding-and-incomplete.zip' 1 'Bitmap header inconsistency'
    Test-Scan 'finding-and-incomplete.zip' 1 'Incomplete: 1.'
    if ($script:failures -gt 0) { throw "$script:failures smoke test(s) failed." }
    Write-Host 'All smoke tests passed.'
} finally {
    foreach ($file in [IO.Directory]::EnumerateFiles($tempDir)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($tempDir)
}
