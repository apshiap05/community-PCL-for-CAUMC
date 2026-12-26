param([string]$ExePath, [string]$ScratchRoot, [string]$LegacyExePath)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot
. (Join-Path $PSScriptRoot 'release-file-name.ps1')
if (-not $ExePath) { $ExePath = Join-Path (Join-Path $repoRoot 'dist') (Get-CaumcReleaseFileName $repoRoot) }
if (-not $ScratchRoot) { $ScratchRoot = Join-Path ([IO.Path]::GetTempPath()) 'CAUMC-updater-tests' }
$testRoot = Join-Path ([IO.Path]::GetFullPath($ScratchRoot)) ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$fixture = Join-Path $repoRoot 'tests/fixtures/UpdateTarget.cs'
$modes = @('success', 'rollback', 'replacement-failure')
if ($LegacyExePath) { $modes += 'legacy-success' }
foreach ($mode in $modes) {
    $caseRoot = Join-Path $testRoot $mode
    New-Item -ItemType Directory -Path $caseRoot | Out-Null
    $target = Join-Path $caseRoot 'PCL-for-CAUMC-98.0.0.exe'
    $newTarget = Join-Path $caseRoot 'PCL-for-CAUMC-99.0.0.exe'
    $package = Join-Path $caseRoot 'package.exe'
    $helper = Join-Path $caseRoot 'updater.exe'
    & $compiler /nologo /target:winexe "/out:$target" $fixture
    if ($LASTEXITCODE) { throw '旧版样例编译失败' }
    & $compiler /nologo /target:winexe /define:NEW_VERSION "/out:$package" $fixture
    if ($LASTEXITCODE) { throw '新版样例编译失败' }
    Copy-Item -LiteralPath $(if ($mode -eq 'legacy-success') { $LegacyExePath } else { $ExePath }) -Destination $helper
    $oldHash = (Get-FileHash -LiteralPath $target).Hash
    $record = Join-Path $caseRoot 'transaction.json'
    if ($mode -eq 'rollback') { Set-Content -LiteralPath ($record + '.fail') -Value 'simulate initialization failure' }
    New-Item -ItemType Directory -Path (Join-Path $caseRoot '.minecraft') | Out-Null
    $gameMarker = Join-Path $caseRoot '.minecraft/player-data.txt'
    Set-Content -LiteralPath $gameMarker -Value 'game-data-unchanged'
    $desktop = Join-Path $caseRoot '测试桌面'
    New-Item -ItemType Directory -Path $desktop | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $oldLink = Join-Path $desktop 'PCL-for-CAUMC-98.0.0.lnk'
    $shortcut = $shell.CreateShortcut($oldLink)
    $shortcut.TargetPath = $target
    $shortcut.Save()
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
    $parent = Start-Process -FilePath $target -ArgumentList '--parent' -WindowStyle Hidden -PassThru
    $tx = [ordered]@{Target=$target; Package=$package; Version='99.0.0.0'; Sha256=(Get-FileHash -LiteralPath $package).Hash;
        Nonce=[guid]::NewGuid().ToString('N'); ParentId=$parent.Id; ParentStarted=$parent.StartTime.ToUniversalTime().Ticks; Status='prepared'; Error=''; UseVersionedFileName=($mode -ne 'legacy-success')}
    $tx | ConvertTo-Json | Set-Content -LiteralPath $record -Encoding UTF8
    $lock = $null
    if ($mode -eq 'replacement-failure') { $lock = [IO.File]::Open($target, 'Open', 'Read', 'Read') }
    $worker = Start-Process -FilePath $helper -ArgumentList @('--caumc-update-helper', ('"' + $record + '"')) -WindowStyle Hidden -PassThru
    try {
        $accepted = $false
        for ($attempt = 0; $attempt -lt 200; $attempt++) {
            Start-Sleep -Milliseconds 25
            try { $current = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json } catch { continue }
            if ($current.Status -eq 'waiting') {
                $current.Status = 'approved'
                $current | ConvertTo-Json | Set-Content -LiteralPath ($record + '.approve') -Encoding UTF8
                [IO.File]::Replace(($record + '.approve'), $record, ($record + '.previous'))
                $accepted = $true
                break
            }
            if ($worker.HasExited) { break }
        }
        if (-not $accepted) { throw "辅助进程未就绪：$record" }
        Stop-Process -Id $parent.Id -Force
        $parent.WaitForExit()
        $parent.Dispose()
        $parent = $null
        if (-not $worker.WaitForExit(120000)) { throw "更新测试超时：$record" }
        $result = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
        if ($mode -eq 'success' -or $mode -eq 'legacy-success') {
            $installed = if ($mode -eq 'legacy-success') { $target } else { $newTarget }
            if ($result.Status -ne 'succeeded' -or [Diagnostics.FileVersionInfo]::GetVersionInfo($installed).FileVersion -ne '99.0.0.0') { throw '真实进程替换失败' }
            $ack = Get-Content -LiteralPath ($record + '.ready') -Raw | ConvertFrom-Json
            $candidate = Get-Process -Id $ack.pid -ErrorAction Stop
            if ($candidate.HasExited) { throw '候选进程提前结束，无法验证运行中的文件改名' }
            & (Join-Path $repoRoot 'tests/bin/Release/net48/CAUMC.Tests.exe') --finish-launcher-update $record $installed $desktop
            if ($LASTEXITCODE) { throw '更新后文件名或桌面快捷方式整理失败' }
            if ((Test-Path -LiteralPath $target) -or -not (Test-Path -LiteralPath $newTarget)) { throw '未按新版版本号改名' }
            $newLink = Join-Path $desktop 'PCL-for-CAUMC-99.0.0.lnk'
            if (-not (Test-Path -LiteralPath $newLink) -or (Test-Path -LiteralPath $oldLink)) { throw '桌面入口没有更新' }
            $shell = New-Object -ComObject WScript.Shell
            $shortcut = $shell.CreateShortcut($newLink)
            if ($shortcut.TargetPath -ne $newTarget -or $shortcut.WorkingDirectory -ne $caseRoot) { throw '桌面入口指向错误' }
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
            if ((Test-Path -LiteralPath ($target + '.caumc-' + $tx.Nonce + '.bak')) -or (Test-Path -LiteralPath $package)) { throw '成功后未清理备份和安装包' }
            Write-Output "PASS $mode 新版 EXE 按版本号命名、桌面快捷方式同步更新并清理旧入口"
        } else {
            if ((Get-FileHash -LiteralPath $target).Hash -ne $oldHash) { throw '失败后原 EXE 不一致' }
            if ((Test-Path -LiteralPath $newTarget) -or -not (Test-Path -LiteralPath $oldLink)) { throw '失败回退没有保留旧版文件名与桌面入口' }
            if ($mode -eq 'rollback') {
                for ($attempt = 0; $attempt -lt 40 -and -not (Test-Path -LiteralPath ($record + '.old-started')); $attempt++) { Start-Sleep -Milliseconds 50 }
                if ($result.Status -ne 'rolledback' -or -not (Test-Path -LiteralPath ($record + '.old-started'))) { throw '未恢复并重新打开旧版' }
                Write-Output 'PASS 新进程初始化失败后，辅助进程恢复旧 EXE 并重新打开旧版'
            } else {
                if ($result.Status -ne 'failed') { throw '替换失败状态未保存' }
                for ($attempt = 0; $attempt -lt 40 -and -not (Test-Path -LiteralPath ($record + '.old-started')); $attempt++) { Start-Sleep -Milliseconds 50 }
                if (-not (Test-Path -LiteralPath ($record + '.old-started'))) { throw '替换失败后没有重新打开原程序' }
                Write-Output 'PASS EXE 被占用导致替换失败时，保留原程序、安装包和错误记录'
            }
        }
        if ((Get-Content -LiteralPath $gameMarker -Raw).Trim() -ne 'game-data-unchanged') { throw '游戏数据发生变化' }
        Write-Output "PASS $mode 游戏目录保持原内容"
    } finally {
        if (Test-Path -LiteralPath ($record + '.ready')) {
            $ack = Get-Content -LiteralPath ($record + '.ready') -Raw | ConvertFrom-Json
            $candidate = Get-Process -Id $ack.pid -ErrorAction SilentlyContinue
            if ($candidate -and -not $candidate.HasExited -and [IO.Path]::GetDirectoryName($candidate.MainModule.FileName) -eq $caseRoot) {
                Stop-Process -Id $candidate.Id -Force
                $candidate.WaitForExit()
            }
            if ($candidate) { $candidate.Dispose() }
        }
        if ($lock) { $lock.Dispose() }
        if (-not $worker.HasExited) { Stop-Process -Id $worker.Id -Force }
        if ($parent) {
            if (-not $parent.HasExited) { Stop-Process -Id $parent.Id -Force }
            $parent.Dispose()
        }
        $worker.Dispose()
    }
}
Write-Output "更新进程验证：$testRoot"
