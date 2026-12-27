# Optional: removes the browser warning, by trusting this project's certificate authority (CA). For Windows.
#
#   powershell -ExecutionPolicy Bypass -File scripts\trust-ca.ps1           Trust it. The app must be running.
#   powershell -ExecutionPolicy Bypass -File scripts\trust-ca.ps1 -Remove   Stop trusting it.
#
# Run this on the computer that has the browser, not in the dev container. It changes only your own user's settings.
# Remove the CA when you have finished: whoever has its private key could imitate any website to your browser.
param([switch]$Remove)
$ErrorActionPreference = 'Stop'

$subject = 'CN=Quiz Buzzer CA'
$store = 'Cert:\CurrentUser\Root'
$port = if ($env:WEB_PORT) { $env:WEB_PORT } else { 8442 }
$site = "https://localhost:$port"
$file = Join-Path ([IO.Path]::GetTempPath()) 'quiz-buzzer-ca.crt'

if (-not $Remove) {
    # Gets the CA from the running app. curl.exe is part of Windows.
    curl.exe -sfk "$site/ca.crt" -o $file
    if ($LASTEXITCODE -ne 0) {
        Write-Host "The app is not running at $site. Start it, wait until that page opens, then try again:"
        Write-Host '  docker compose up'
        Write-Host 'If you use the dev container, start it there. If the port is different, set WEB_PORT.'
        exit 1
    }
    if ([Security.Cryptography.X509Certificates.X509Certificate2]::new($file).Subject -ne $subject) {
        Write-Host "Something else is running at $site, so nothing was changed."
        exit 1
    }
}

# Remove any earlier copy first, because the CA changes when the project's volumes are deleted.
Get-ChildItem $store | Where-Object Subject -eq $subject | Remove-Item

if ($Remove) {
    Write-Host 'Done. Your browsers no longer trust the Quiz Buzzer CA. Restart them to see the change.'
}
else {
    # Windows asks you to confirm.
    Import-Certificate -FilePath $file -CertStoreLocation $store | Out-Null
    Remove-Item $file
    Write-Host "Done. Restart your browser, then open $site"
}
