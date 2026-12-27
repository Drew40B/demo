# Optional: removes the browser warning, by trusting this project's certificate authority (CA). For Windows.
#
#   powershell -ExecutionPolicy Bypass -File scripts\trust-ca.ps1           Trust it. Needs
#                                             quiz-buzzer-ca.crt in the quiz-buzzer folder, see the README.
#   powershell -ExecutionPolicy Bypass -File scripts\trust-ca.ps1 -Remove   Stop trusting it.
#
# Run this on the computer that has the browser, not in the dev container. It changes only your own user's settings.
# Remove the CA when you have finished: whoever has its private key could imitate any website to your browser.
param([switch]$Remove)
$ErrorActionPreference = 'Stop'

$subject = 'CN=Quiz Buzzer CA'
$file = Join-Path (Split-Path $PSScriptRoot) 'quiz-buzzer-ca.crt'
$store = 'Cert:\CurrentUser\Root'

if (-not $Remove) {
    if (-not (Test-Path $file) -or
        [Security.Cryptography.X509Certificates.X509Certificate2]::new($file).Subject -ne $subject) {
        Write-Error ("$file is missing, or is not this project's CA. Start the system, then save it with this " +
            "command: docker compose cp web-app:/certificates/ca.crt quiz-buzzer-ca.crt")
    }
}

# Remove any earlier copy first, because the CA changes when the project's volumes are deleted.
Get-ChildItem $store | Where-Object Subject -eq $subject | Remove-Item

if ($Remove) {
    Write-Host 'Your browsers no longer trust the Quiz Buzzer CA.'
}
else {
    # Windows asks you to confirm.
    Import-Certificate -FilePath $file -CertStoreLocation $store | Out-Null
    Write-Host 'Your browsers now trust the Quiz Buzzer CA.'
}
Write-Host 'Restart the browser to see the change.'
