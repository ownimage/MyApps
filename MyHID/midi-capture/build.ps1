param(
    [string]$Configuration = "Release"
)

# Build the solution
Write-Host "Building MIDI_Capture..." -ForegroundColor Green

try {
    # Create output directory if it doesn't exist
    $outputDir = "out"
    if (!(Test-Path $outputDir)) {
        New-Item -ItemType Directory -Path $outputDir
        Write-Host "Created output directory: $outputDir" -ForegroundColor Yellow
    }

    # Restore packages
    Write-Host "Restoring NuGet packages..." -ForegroundColor Green
    dotnet restore
    
    # Build the solution
    Write-Host "Building solution..." -ForegroundColor Green
    dotnet build -c $Configuration --no-restore
    
    # Publish the application
    Write-Host "Publishing application..." -ForegroundColor Green
    dotnet publish -c $Configuration -o $outputDir --no-build
    
    # Create ZIP file
    $zipFileName = "MIDI_Capture.zip"
    $zipPath = Join-Path $PSScriptRoot $zipFileName
    
    Write-Host "Creating ZIP archive: $zipFileName" -ForegroundColor Green
    Compress-Archive -Path "$outputDir\*" -DestinationPath $zipPath -Force
    
    Write-Host "Build completed successfully!" -ForegroundColor Green
    Write-Host "Output directory: $outputDir" -ForegroundColor Yellow
    Write-Host "ZIP file: $zipPath" -ForegroundColor Yellow
    
} catch {
    Write-Error "Build failed: $($_.Exception.Message)"
    Write-Error "Stack trace: $($_.Exception.StackTrace)"
    exit 1
}