param(
    [int]$Port = 8899
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP 'kunai-testserver'
New-Item -ItemType Directory -Force -Path $root | Out-Null

function New-TestFile([string]$Path, [long]$Size) {
    if (Test-Path $Path) { return }
    $buffer = New-Object byte[] (1MB)
    [System.Random]::new(42).NextBytes($buffer)
    $fs = [System.IO.File]::Create($Path)
    $written = 0L
    while ($written -lt $Size) {
        $chunk = [int][Math]::Min([long]$buffer.Length, $Size - $written)
        $fs.Write($buffer, 0, $chunk)
        $written += $chunk
    }
    $fs.Close()
}

New-TestFile (Join-Path $root 'range.bin')    (8MB)
New-TestFile (Join-Path $root 'norange.bin')  (4MB)
Write-Host "test files ready in $root"

$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add("http://localhost:$Port/")
$listener.Start()
Write-Host "listening on http://localhost:$Port/  (range.bin / norange.bin / fail)"

$script = {
    param($ctx, $root)

    $req = $ctx.Request
    $res = $ctx.Response

    try {
        $name = $req.Url.AbsolutePath.TrimStart('/')

        if ($name -eq 'fail') {
            $res.StatusCode = 403
            $res.Close()
            return
        }

        $file = Join-Path $root $name
        if (-not (Test-Path $file)) {
            $res.StatusCode = 404
            $res.Close()
            return
        }

        $bytes = [System.IO.File]::ReadAllBytes($file)
        $total = $bytes.Length
        $allowsRange = $name -like 'range*'

        $rangeHeader = $req.Headers['Range']

        # Fixed timestamp so the client's "use server last-modified time" option is verifiable.
        $res.Headers.Add('Last-Modified', 'Sat, 02 Jan 2021 03:04:05 GMT')

        if ($allowsRange -and $rangeHeader) {
            $m = [regex]::Match($rangeHeader, 'bytes=(\d+)-(\d*)')
            if ($m.Success) {
                $start = [long]$m.Groups[1].Value
                $end = if ($m.Groups[2].Value) { [long]$m.Groups[2].Value } else { $total - 1 }
                if ($start -lt $total) {
                    $end = [Math]::Min($end, $total - 1)
                    $len = [int]($end - $start + 1)
                    $res.StatusCode = 206
                    $res.Headers.Add('Accept-Ranges', 'bytes')
                    $res.Headers.Add('Content-Range', "bytes $start-$end/$total")
                    $res.ContentLength64 = $len
                    $res.OutputStream.Write($bytes, [int]$start, $len)
                    $res.Close()
                    return
                }
            }
        }

        $res.StatusCode = 200
        $res.ContentType = 'application/octet-stream'
        $res.ContentLength64 = $total
        if ($allowsRange) { $res.Headers.Add('Accept-Ranges', 'bytes') }
        $res.OutputStream.Write($bytes, 0, $total)
        $res.Close()
    }
    catch {
        try { $res.StatusCode = 500; $res.Close() } catch { }
    }
}

while ($listener.IsListening) {
    try { $ctx = $listener.GetContext() } catch { break }
    # One thread job per request so the client's parallel range requests are really parallel.
    Start-ThreadJob -ScriptBlock $script -ArgumentList $ctx, $root | Out-Null
}
