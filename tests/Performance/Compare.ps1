param(
    [Parameter(Mandatory)] [string] $Candidate,
    [ValidateRange(2, 20)] [int] $Trials = 3,
    [ValidateRange(1, 120)] [int] $IdleSeconds = 30,
    [string] $OutputDirectory = 'performance-results'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$base = '768ab44631534af74bd957a533e9fb1d2148d54e'
$lazy = 'ba7b3dc3d6937932d13b229414e6356896962ac2'
$repository = (git -C $PSScriptRoot rev-parse --show-toplevel).Trim()
$Candidate = (git -C $repository rev-parse --verify "${Candidate}^{commit}").Trim()
$versions = [ordered]@{ before = $base; lazy = $lazy; candidate = $Candidate }
# The PR workflow passes the base SHA. Compare borderless sidebar, diagnostics and color schemes on the exact reviewed head on the same runner.
if ($env:GITHUB_EVENT_NAME -eq 'pull_request' -and $env:GITHUB_EVENT_PATH) {
    $pr = (Get-Content -Raw -LiteralPath $env:GITHUB_EVENT_PATH | ConvertFrom-Json).pull_request
    if ($Candidate -eq $pr.base.sha) {
        $versions = [ordered]@{ before = $Candidate; candidate = $pr.head.sha }
    }
}
$output = New-Item -ItemType Directory -Path $OutputDirectory -Force
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "clipai-perf-$([guid]::NewGuid())")
$worktrees = [Collections.Generic.List[string]]::new()
$probes = @{}

function Invoke-Probe([string] $name, [string] $fixture, [int] $count, [int] $seconds) {
    $workspace = Join-Path $root.FullName "trial-$([guid]::NewGuid())"
    Copy-Item -LiteralPath $fixture -Destination $workspace -Recurse
    try {
        $result = & $probes[$name] measure $workspace $count $seconds
        return ($result | ConvertFrom-Json -ErrorAction Stop)
    }
    finally {
        Remove-Item -LiteralPath $workspace -Recurse -Force
    }
}

try {
    foreach ($name in $versions.Keys) {
        $checkout = Join-Path $root.FullName $name
        git -C $repository worktree add --detach $checkout $versions[$name]
        $worktrees.Add($checkout)
        $source = Join-Path $checkout 'tests/Performance'
        New-Item -ItemType Directory -Path $source -Force | Out-Null
        Copy-Item (Join-Path $PSScriptRoot 'Program.cs'), (Join-Path $PSScriptRoot 'ClipAi.Performance.csproj') $source -Force
        # Run each probe with the runtime of the revision under test.
        $app = [xml](Get-Content (Join-Path $checkout 'ClipAi.csproj') -Raw)
        $tfm = $app.Project.PropertyGroup.TargetFramework | Where-Object { $_ } | Select-Object -First 1
        if ($tfm -notin 'net9.0-windows','net10.0-windows') { throw "Unexpected framework $tfm" }
        $project = Join-Path $source 'ClipAi.Performance.csproj'
        $probe = [xml](Get-Content $project -Raw)
        $probe.Project.PropertyGroup.TargetFramework = $tfm
        $probe.Save($project)
        Write-Host "$name uses $tfm"
        $build = Join-Path $root.FullName "$name-build"
        $options = @('-c', 'Release', '-o', $build, '-warnaserror')
        if ($tfm -eq 'net9.0-windows') { $options += '-p:CheckEolTargetFramework=false' }
        dotnet build $project @options
        $probes[$name] = Join-Path $build 'ClipAi.GuiChecks.exe'
    }

    $fixtures = Join-Path $root.FullName 'fixtures'
    & $probes['candidate'] seed $fixtures
    $rows = [Collections.Generic.List[object]]::new()
    foreach ($scenario in @('text', 'images')) {
        $fixture = Join-Path $fixtures $scenario
        $count = if ($scenario -eq 'images') { 8 } else { 0 }
        foreach ($name in $versions.Keys) {
            Invoke-Probe $name $fixture $count 1 | Out-Null
        }

        for ($trial = 0; $trial -lt $Trials; $trial++) {
            $names = @($versions.Keys)
            if ($trial % 2 -eq 1) { [Array]::Reverse($names) }
            foreach ($name in $names) {
                $row = Invoke-Probe $name $fixture $count $IdleSeconds
                $row | Add-Member -NotePropertyMembers @{
                    Scenario = $scenario; Revision = $name; Commit = $versions[$name]; Trial = $trial + 1
                }
                $rows.Add($row)
                $row | ConvertTo-Json -Compress
            }
        }
    }

    function Format-Range($group, [string] $metric) {
        $sorted = @($group | ForEach-Object { $_.$metric } | Where-Object { $null -ne $_ } | Sort-Object)
        if ($sorted.Count -eq 0) { return '—' }
        $mid = [int][Math]::Floor($sorted.Count / 2)
        $median = if ($sorted.Count % 2) { $sorted[$mid] } else { ($sorted[$mid - 1] + $sorted[$mid]) / 2 }
        return '{0:F1} ({1:F1}–{2:F1})' -f $median, $sorted[0], $sorted[-1]
    }

    $os = Get-CimInstance Win32_OperatingSystem
    $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
    $sdk = dotnet --version
    $runtime = dotnet --list-runtimes | Where-Object { $_ -like 'Microsoft.WindowsDesktop.App 9.*' }
    $summary = @(
        '# ClipAI workspace benchmark'
        ''
        "Windows: $($os.Caption) $($os.BuildNumber). Runner image: $env:ImageVersion. CPU: $($cpu.Name). Logical processors: $([Environment]::ProcessorCount). RAM MiB: $([Math]::Round($os.TotalVisibleMemorySize / 1024)). SDK: $sdk."
        "Desktop runtime candidates: $($runtime -join ', '). $Trials trials, $IdleSeconds seconds of idle per trial, one warm-up per revision and scenario."
        ''
        '| Scenario | Revision | Commit | Ready ms | Idle CPU ms | Private MiB | Working set MiB | First image ms | Image CPU ms | Image private MiB | Edit CPU ms | Edit private MiB | Diff ms | Diff CPU ms | Diff private MiB |'
        '| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |'
    )
    foreach ($group in $rows | Group-Object Scenario, Revision) {
        $first = $group.Group[0]
        $metrics = @('ReadyMs', 'IdleCpuMs', 'PrivateMiB', 'WorkingMiB', 'ImageMs', 'ImageCpuMs', 'ImagePrivateMiB', 'EditCpuMs', 'EditPrivateMiB', 'DiffMs', 'DiffCpuMs', 'DiffPrivateMiB') |
            ForEach-Object { Format-Range $group.Group $_ }
        $summary += "| $($first.Scenario) | $($first.Revision) | $($first.Commit) | $($metrics -join ' | ') |"
    }
    $summary += '', 'Values are medians (min–max). Warmed same-host runs using an isolated synthetic workspace and the production PreviewForm including the menu bar and editor theme when present. Image timing includes UI polling and excludes OCR. Editing appends 100 characters via SelectedText, pumping UI messages after each change. Private memory snapshots are not peaks. This is a VM comparison when run in Actions.'
    $rows | Export-Csv (Join-Path $output.FullName 'trials.csv') -NoTypeInformation
    $summary | Set-Content (Join-Path $output.FullName 'summary.md') -Encoding utf8
    $summary | Write-Output
    if ($env:GITHUB_STEP_SUMMARY) { $summary | Add-Content $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
}
finally {
    foreach ($checkout in $worktrees) {
        git -C $repository worktree remove --force $checkout
    }
    Remove-Item -LiteralPath $root.FullName -Recurse -Force
}
