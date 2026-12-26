function Get-CaumcReleaseFileName([string]$SourceRoot) {
    $assemblyInfo = [IO.File]::ReadAllText((Join-Path $SourceRoot 'Plain Craft Launcher 2/My Project/AssemblyInfo.vb'))
    $versionMatch = [regex]::Match($assemblyInfo, 'AssemblyFileVersion\("([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)"\)')
    if (-not $versionMatch.Success) { throw '无法读取启动器发布版本号。' }
    $version = [version]$versionMatch.Groups[1].Value
    $releaseVersion = if ($version.Revision -gt 0) { $version.ToString(4) } else { $version.ToString(3) }
    return "PCL-for-CAUMC-$releaseVersion.exe"
}
