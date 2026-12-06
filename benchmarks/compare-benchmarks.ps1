<#
.SYNOPSIS
Runs the FpsBenchmark scenarios on two git refs and prints a before/after table.

.DESCRIPTION
Each ref is checked out into a temporary git worktree, so the working tree is never touched. The benchmark sources of
the current working tree (examples/FpsBenchmark) are copied over the worktree's copy, so a ref that predates the
benchmark can still be measured with the same scenarios. Every scenario runs --Runs times in fresh processes and the
median is compared.

.EXAMPLE
./benchmarks/compare-benchmarks.ps1 -Before main -After HEAD
./benchmarks/compare-benchmarks.ps1 -Before main -After HEAD -Seconds 10 -Runs 5 -Scenario tree,markdown
#>
[CmdletBinding()]
param(
    [string]$Before = 'main',
    [string]$After = 'HEAD',
    [int]$Seconds = 8,
    [int]$Runs = 3,
    [string]$Framework = 'net10.0',
    [string]$Size = '120x40',
    [string[]]$Scenario = @('flat', 'tree', 'markdown', 'list', 'table')
)

$ErrorActionPreference = 'Stop'

# With 'powershell -File' a value like tree,markdown arrives as one string instead of an array.
$Scenario = @($Scenario | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$repo = (git rev-parse --show-toplevel).Trim()
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("razorconsole-bench-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null

# Extra arguments per scenario, the same ones the numbers in the pull request use.
$scenarioArgs = @{
    flat     = @('--mode', 'flat', '--rows', '20')
    tree     = @('--mode', 'tree', '--panels', '20', '--rows', '3')
    markdown = @('--mode', 'markdown')
    list     = @('--mode', 'list', '--items', '1000')
    table    = @('--mode', 'table', '--rows', '50')
}

function Measure-Ref([string]$ref, [string]$label) {
    $tree = Join-Path $work $label
    git -C $repo worktree add --detach $tree $ref | Out-Null
    try {
        # Run the current benchmark sources against the ref's library code.
        Copy-Item -Recurse -Force (Join-Path $repo 'examples/FpsBenchmark/*') (Join-Path $tree 'examples/FpsBenchmark')
        foreach ($file in 'mise.toml', 'global.json') {
            if ((Test-Path (Join-Path $repo $file)) -and -not (Test-Path (Join-Path $tree $file))) {
                Copy-Item (Join-Path $repo $file) $tree
            }
        }

        $project = Join-Path $tree 'examples/FpsBenchmark/FpsBenchmark.csproj'
        Write-Host "Building $label ($ref)..."
        dotnet build $project -c Release -f $Framework --nologo -v quiet | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Build of $ref failed." }

        $results = @{}
        foreach ($name in $Scenario) {
            $out = Join-Path $work "$label-$name.json"
            Write-Host "  $label $name x$Runs..."
            $benchArgs = $scenarioArgs[$name] + @('--size', $Size, '--seconds', $Seconds, '--runs', $Runs, '--format', 'json', '--out', $out)
            # The benchmark reports run progress on stderr, which PowerShell 5 turns into an error under 'Stop'.
            $previousPreference = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            dotnet run -c Release --no-build -f $Framework --project $project -- @benchArgs 2>&1 | Out-Null
            $ErrorActionPreference = $previousPreference
            if (-not (Test-Path $out)) { throw "No result for $name on $ref." }
            $results[$name] = Get-Content $out -Raw | ConvertFrom-Json
        }

        return $results
    }
    finally {
        git -C $repo worktree remove --force $tree | Out-Null
    }
}

try {
    $beforeResults = Measure-Ref $Before 'before'
    $afterResults = Measure-Ref $After 'after'

    $rows = foreach ($name in $Scenario) {
        $b = $beforeResults[$name]
        $a = $afterResults[$name]
        [pscustomobject]@{
            Scenario         = $name
            'FPS before'     = [math]::Round($b.drawnFps, 1)
            'FPS after'      = [math]::Round($a.drawnFps, 1)
            'FPS change'     = ('{0:+0.0;-0.0}%' -f (($a.drawnFps / $b.drawnFps - 1) * 100))
            'p95 ms before'  = [math]::Round($b.frameMsP95, 2)
            'p95 ms after'   = [math]::Round($a.frameMsP95, 2)
            'KB/frame before' = [math]::Round($b.allocatedBytesPerFrame / 1024, 0)
            'KB/frame after' = [math]::Round($a.allocatedBytesPerFrame / 1024, 0)
        }
    }

    Write-Host ''
    Write-Host "Before: $Before   After: $After   ($Seconds s x $Runs runs, median, $Size, $Framework)"
    $rows | Format-Table -AutoSize
}
finally {
    git -C $repo worktree prune | Out-Null
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
