param(
    [string]$WorkspaceFolder
)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "artifact-manifest.ps1")

$ver = Get-Content -LiteralPath (Join-Path $WorkspaceFolder 'version.txt') -First 1
if (-not $ver) {
    throw 'Could not read version from version.txt'
}

$artifacts = Get-McsArtifacts $ver
foreach ($artifact in $artifacts) {
    $artifact.ZipPath = Join-Path $WorkspaceFolder $artifact.ZipFile
    if (-not (Test-Path -LiteralPath $artifact.ZipPath -PathType Leaf)) {
        throw "File not found: $($artifact.ZipPath)"
    }
}

if (-not $env:VT_API_KEY) {
    throw 'VT_API_KEY is required to verify reports online.'
}

Add-Type -AssemblyName System.Net.Http
$client = New-Object System.Net.Http.HttpClient
$failed = $false
try {
    $client.DefaultRequestHeaders.Add('x-apikey', $env:VT_API_KEY)
    foreach ($artifact in $artifacts) {
        try {
            $zipHash = (Get-FileHash -LiteralPath $artifact.ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
            $reportUrl = "https://www.virustotal.com/gui/file/$zipHash"
            $outputPath = Join-Path $WorkspaceFolder $artifact.ReportFile
            Write-Host "Checking $($artifact.ZipFile) on VirusTotal by SHA256: $zipHash"
            $uri = "https://www.virustotal.com/api/v3/files/$zipHash"
            $lookupByHash = $true
            $complete = $false
            $maxRetries = 36
            for ($i = 0; $i -le $maxRetries; $i++) {
                if ($i -gt 0) {
                    Start-Sleep -Seconds $(if ($i -eq 1) { 20 } else { 10 })
                }
                $response = $client.GetAsync($uri).GetAwaiter().GetResult()
                try {
                    if ($lookupByHash -and $response.StatusCode -eq 404) {
                        # Only the initial lookup can trigger an upload. A pending scan may still return 404.
                        if ($i -gt 0) {
                            continue
                        }
                        $errorBody = $response.Content.ReadAsStringAsync().Result | ConvertFrom-Json
                        if ($errorBody.error.code -ne 'NotFoundError') {
                            throw "Unexpected HTTP 404: $($errorBody.error.code)"
                        }
                    }
                    else {
                        $null = $response.EnsureSuccessStatusCode()
                        $report = $response.Content.ReadAsStringAsync().Result | ConvertFrom-Json
                        if ($lookupByHash) {
                            if ($report.data.id -ne $zipHash) {
                                throw 'Online file report does not match the ZIP SHA256.'
                            }
                            $attributes = $report.data.attributes
                            $complete = $attributes.last_analysis_date -gt 0 -and $null -ne $attributes.last_analysis_results -and
                                @($attributes.last_analysis_results.PSObject.Properties).Count -gt 0
                        }
                        elseif ($report.data.attributes.status -eq 'completed') {
                            if ($report.meta.file_info.sha256 -ne $zipHash) {
                                throw 'Completed scan does not match the ZIP SHA256.'
                            }
                            $complete = $true
                        }
                        if ($complete) {
                            if ($i -eq 0) {
                                Write-Host 'Verified existing online scan results. Skipping upload.'
                            }
                            break
                        }
                        Write-Host 'Waiting for VirusTotal scan results...'
                        continue
                    }
                }
                finally {
                    $response.Dispose()
                }

                Write-Host "Uploading $($artifact.ZipFile) to VirusTotal..."
                $content = New-Object System.Net.Http.MultipartFormDataContent
                try {
                    $streamContent = [System.Net.Http.StreamContent]::new([IO.File]::OpenRead($artifact.ZipPath))
                    $content.Add($streamContent, 'file', $artifact.ZipFile)
                    $streamContent.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('application/zip')
                    $response = $client.PostAsync('https://www.virustotal.com/api/v3/files', $content).GetAwaiter().GetResult()
                    try {
                        $upload = $response.Content.ReadAsStringAsync().Result | ConvertFrom-Json
                        if ($response.StatusCode -eq 409 -and $upload.error.code -eq 'AlreadySubmittedError') {
                            Write-Host 'Already submitted. Waiting for the existing file report...'
                            continue
                        }
                        if (-not $response.IsSuccessStatusCode -or -not $upload.data.id) {
                            throw "Upload failed: $($response.StatusCode) $($upload.error.code) $($upload.error.message)"
                        }
                        $lookupByHash = $false
                        $uri = "https://www.virustotal.com/api/v3/analyses/$($upload.data.id)"
                    }
                    finally {
                        $response.Dispose()
                    }
                }
                finally {
                    $content.Dispose()
                }
            }
            if (-not $complete) {
                throw 'Scan did not complete within the expected time.'
            }
            Set-Content -LiteralPath $outputPath -Value $reportUrl -Encoding ASCII
            Write-Host "$($artifact.Name) VT: $reportUrl"
        }
        catch {
            $failed = $true
            Write-Warning "$($artifact.ZipFile): $_"
        }
    }
}
finally {
    $client.Dispose()
}
if ($failed) {
    exit 1
}
