# Generates only artificial documents, embeddings and judgments.
param([uint32] $Seed = 20261204)

$ErrorActionPreference = 'Stop'
$script:evalState = [uint64] $Seed

function Get-Next([int] $Upper) {
    # A 32-bit linear congruential generator makes the fixture independent of PowerShell and .NET random implementations.
    $script:evalState = (1664525 * $script:evalState + 1013904223) % 4294967296
    return [int] ($script:evalState % $Upper)
}

function Get-Text([string] $Term, [int] $Repeat) {
    $fillers = @('manual', 'system', 'design', 'parts', 'diagram', 'module', 'reference', 'example')
    return ((@($Term) * $Repeat) + $fillers[0..(7 - $Repeat)]) -join ' '
}

$topics = @('quartz', 'turbine', 'cedar', 'basalt', 'orchard', 'glacier', 'copper', 'lantern')
for ($idx = $topics.Length - 1; $idx -gt 0; $idx--) {
    $swap = Get-Next ($idx + 1)
    $topics[$idx], $topics[$swap] = $topics[$swap], $topics[$idx]
}

$documents = [System.Collections.Generic.List[string]]::new()
$queries = [System.Collections.Generic.List[string]]::new()
$qrels = [System.Collections.Generic.List[string]]::new()

for ($idx = 0; $idx -lt $topics.Length; $idx++) {
    $topic = $topics[$idx]
    $queryId = 'q' + ($idx + 1).ToString('D2', [CultureInfo]::InvariantCulture)
    $queryVector = [int[]]::new($topics.Length)
    $queryVector[$idx] = 1
    $query = [ordered] @{ id = $queryId; text = $topic; vector = $queryVector }
    $queries.Add('    ' + (ConvertTo-Json -InputObject $query -Compress -Depth 4))

    # Equal field lengths yield lexical ranks by term count. Dot product with the
    # query basis vector yields dense ranks independently of incidental coordinates.
    $coordinates = @(820, 710, 100, 960)
    $repeats = @(3, 2, 4, 0)
    $grades = @(3, 1, 0, 0)
    $suffixes = @('primary', 'secondary', 'lexical-decoy', 'vector-decoy')
    for ($role = 0; $role -lt $coordinates.Length; $role++) {
        $id = "$queryId-$($suffixes[$role])"
        $vector = [int[]]::new($topics.Length)
        $vector[$idx] = $coordinates[$role] + (Get-Next 20)
        $vector[($idx + 1) % $topics.Length] = Get-Next 31
        $doc = [ordered] @{ id = $id; text = (Get-Text $topic $repeats[$role]); vector = $vector }
        $documents.Add('    ' + (ConvertTo-Json -InputObject $doc -Compress -Depth 4))
        $qrels.Add("$queryId 0 $id $($grades[$role])")
    }
}

$outputPath = Join-Path $PSScriptRoot '../data/evaluation'
$encoding = [Text.UTF8Encoding]::new($false)
$dataset = @(
    '{'
    ('  "dimensions": ' + $topics.Length + ',')
    '  "documents": ['
    ($documents -join ",`n")
    '  ],'
    '  "queries": ['
    ($queries -join ",`n")
    '  ]'
    '}'
)
[IO.File]::WriteAllText((Join-Path $outputPath 'synthetic.json'), ($dataset -join "`n") + "`n", $encoding)
[IO.File]::WriteAllText((Join-Path $outputPath 'synthetic.qrels'), ($qrels -join "`n") + "`n", $encoding)
