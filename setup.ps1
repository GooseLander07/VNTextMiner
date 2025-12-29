<#
.SYNOPSIS
    VNTextMiner Auto-Installer
    Downloads app, dictionaries, and JLPT data.
#>

$ErrorActionPreference = "Stop"
$appName = "VNTextMiner"
$installDir = "$env:LOCALAPPDATA\$appName"
$desktop = [Environment]::GetFolderPath("Desktop")
$startMenu = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs"

$urlAppZip   = "https://github.com/GooseLander07/VNTextMiner/releases/download/v1.2.0/VNTextMiner_v1.2.0.zip"
$urlMeCabDic = "https://github.com/GooseLander07/VNTextMiner/releases/download/v1.1.0/NMeCab-dic.zip" 
$urlJitendex = "https://github.com/GooseLander07/VNTextMiner/releases/download/v1.1.0/jitendex.zip" 
$urlJlptCsv  = "https://github.com/GooseLander07/VNTextMiner/releases/download/v1.2.0/jlpt.csv"

Write-Host "=== VNTextMiner Installer ===" -ForegroundColor Cyan

# 1. Check .NET 8
Write-Host "[1/6] Checking for .NET 8..."
try {
    dotnet --list-runtimes | Select-String "Microsoft.WindowsDesktop.App 8." > $null
    Write-Host "   -> .NET 8 found." -ForegroundColor Green
} catch {
    Write-Warning "   -> .NET 8 Desktop Runtime not found! Please download it from: https://dotnet.microsoft.com/download/dotnet/8.0"
    Pause
    Exit
}

# 2. Prepare Directory
Write-Host "[2/6] Preparing Installation Directory: $installDir"
if (Test-Path $installDir) { Remove-Item -Path $installDir -Recurse -Force }
New-Item -Path $installDir -ItemType Directory | Out-Null

# 3. Download & Install App
Write-Host "[3/6] Downloading App..."
try {
    Invoke-WebRequest -Uri $urlAppZip -OutFile "$installDir\app.zip"
    Expand-Archive -Path "$installDir\app.zip" -DestinationPath $installDir -Force
    Remove-Item "$installDir\app.zip"
} catch {
    Write-Error "Failed to download App. Link might be broken."
    Pause
    Exit
}

# 4. Download Dictionaries
Write-Host "[4/6] Downloading Dictionaries..."

# A. Jitendex
Write-Host "   -> Downloading Jitendex..."
try {
    Invoke-WebRequest -Uri $urlJitendex -OutFile "$installDir\jitendex.zip"
} catch {
    Write-Warning "   -> Failed to download Jitendex."
}

# B. MeCab Dictionary
Write-Host "   -> Setting up MeCab Dictionary..."
$dicDir = "$installDir\dic"
New-Item -Path $dicDir -ItemType Directory -Force | Out-Null

try {
    $zipPath = "$dicDir\mecab-dic.zip"
    Invoke-WebRequest -Uri $urlMeCabDic -OutFile $zipPath
    Expand-Archive -Path $zipPath -DestinationPath $dicDir -Force
    if (Test-Path $zipPath) { Remove-Item -Path $zipPath -Force }
} catch {
    Write-Warning "   -> Failed to download MeCab Dictionary."
}

# 5. Download JLPT Data (NEW)
Write-Host "[5/6] Downloading JLPT Data..."
try {
    # Save directly to root (JlptService will find it there)
    Invoke-WebRequest -Uri $urlJlptCsv -OutFile "$installDir\jlpt.csv"
    Write-Host "   -> JLPT CSV downloaded." -ForegroundColor Green
} catch {
    Write-Warning "   -> Failed to download jlpt.csv. Visual indicators might not work."
}

# 6. Create Shortcuts
Write-Host "[6/6] Creating Shortcuts..."
try {
    $exePath = "$installDir\OverlayApp.exe"
    
    # Handle nesting
    if (-not (Test-Path $exePath)) {
        $subItems = Get-ChildItem -Path $installDir -Directory
        if ($subItems.Count -eq 1) {
            $subPath = "$installDir\" + $subItems[0].Name + "\OverlayApp.exe"
            if (Test-Path $subPath) {
                $exePath = $subPath
                $installDir = "$installDir\" + $subItems[0].Name
                
                # Move JLPT CSV to new inner root if necessary
                if (Test-Path "$installDir\..\jlpt.csv") {
                    Move-Item "$installDir\..\jlpt.csv" "$installDir\jlpt.csv"
                }
            }
        }
    }

    if (Test-Path $exePath) {
        $wshShell = New-Object -ComObject WScript.Shell

        $shortcutDesktop = $wshShell.CreateShortcut("$desktop\$appName.lnk")
        $shortcutDesktop.TargetPath = $exePath
        $shortcutDesktop.WorkingDirectory = $installDir
        $shortcutDesktop.IconLocation = "$exePath,0"
        $shortcutDesktop.Save()

        $shortcutStart = $wshShell.CreateShortcut("$startMenu\$appName.lnk")
        $shortcutStart.TargetPath = $exePath
        $shortcutStart.WorkingDirectory = $installDir
        $shortcutStart.IconLocation = "$exePath,0"
        $shortcutStart.Save()

        Write-Host "Success! Installed to Desktop and Start Menu." -ForegroundColor Green
    } else {
        Write-Error "Could not find OverlayApp.exe."
    }
} catch {
    Write-Error "Failed to create shortcuts."
}

Pause