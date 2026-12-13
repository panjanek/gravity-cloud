# Generate one camera action per simulation step for repeatable live web profiles.
param([string]$Path = 'captures/web-motion.json')
$ErrorActionPreference = 'Stop'
$actions = for ($i = 0; $i -lt 512; $i++) {
    $step = $i + 1
    if ($i % 16 -eq 3 -and $i -ge 128 -and $i -lt 384) {
        $amount = if ($i -lt 256) { 0.35 } else { -0.35 }
        @{ step = $step; action = 'dolly'; amount = $amount; x = 0.46; y = 0.55 }
    }
    elseif ($i % 4 -eq 0) {
        @{ step = $step; action = 'pan'; dx = 0.0016; dy = -0.0007 }
    }
    else {
        @{ step = $step; action = 'orbit'; dx = 0.0014; dy = [Math]::Round(0.001 * [Math]::Sin($step / 70), 6) }
    }
}
$parent = Split-Path -Parent $Path
if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
ConvertTo-Json -InputObject $actions -Compress | Set-Content -LiteralPath $Path -Encoding ASCII
