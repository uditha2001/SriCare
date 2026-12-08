param([string] $Destination = '.env')
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Destination) { throw "An environment file already exists at $Destination." }
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
function New-Secret([bool] $base64 = $false) {
    $bytes = New-Object byte[] 32
    $rng.GetBytes($bytes)
    if ($base64) { return [Convert]::ToBase64String($bytes) }
    return [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
}
try {
    $configuration = foreach ($line in Get-Content -LiteralPath '.env.example') {
        if ($line -match '^([A-Z][A-Z0-9_]*)=$') {
            $key = $Matches[1]
            if ($key -eq 'DEMO_ADMIN_PASSWORD') { "$key=Demo!a1$(New-Secret)" }
            elseif ($key -eq 'NOTICE_KEY') { "$key=$(New-Secret $true)" }
            elseif ($key -in 'NOTIFICATION_FAIL_RECIPIENT', 'PROVISIONING_FAILURE_CODE') { $line }
            else { "$key=$(New-Secret)" }
        }
        elseif ($line -match '^DEMO_(ENABLED|INTEGRATIONS)=') { ($line -replace '=.*$', '=true') }
        elseif ($line -match '^AUTH_REQUESTS_PER_MINUTE=') { 'AUTH_REQUESTS_PER_MINUTE=120' }
        else { $line }
    }
    New-Item -ItemType File -Path $Destination -ErrorAction Stop | Out-Null
    Set-Content -LiteralPath $Destination -Value $configuration -Encoding ascii
}
finally { $rng.Dispose() }
Write-Output "Created $Destination with development-only credentials."
