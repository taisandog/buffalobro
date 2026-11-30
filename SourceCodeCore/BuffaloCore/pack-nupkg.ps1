<#
.SYNOPSIS
    批量编译并将 BuffaloCore 下所有类库打包为 .nupkg。
.EXAMPLE
    .\pack-nupkg.ps1
    使用脚本开头的默认目录输出。
.EXAMPLE
    .\pack-nupkg.ps1 "E:\BuffaloPackage"
    将所有 .nupkg 输出到指定目录。
#>
param(
    # ==================== 默认配置区 ====================
    # 默认输出目录（可直接修改此处，也可在调用脚本时通过第 1 个参数传入覆盖）
    [Parameter(Position = 0)]
    [string]$OutputDir = "E:\BuffaloPackage",

    # 编译配置（Release / Debug）
    [Parameter(Position = 1)]
    [string]$Configuration = "Release"
    # ====================================================
)

$ErrorActionPreference = "Stop"
$ScriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    throw "输出目录 OutputDir 不能为空。"
}

# 若传入相对路径，则相对于当前调用目录解析；不存在则自动创建
if (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path (Get-Location).Path $OutputDir
}
if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}
$ResolvedOutputDir = (Resolve-Path -LiteralPath $OutputDir).Path

# 按依赖层级优先排序，并自动发现所有 Buffalo.* 类库项目（排除 Backup / 测试项目）
$PriorityOrder = @(
    "Buffalo.Kernel",
    "Buffalo.ArgCommon",
    "Buffalo.IOCP",
    "Buffalo.DB"
)

$AllProjects = Get-ChildItem -Path $ScriptRoot -Directory -Filter "Buffalo.*" |
    ForEach-Object {
        Get-ChildItem -Path $_.FullName -Filter "Buffalo.*.csproj" -File |
            Where-Object { $_.Name -notlike "*Backup*" }
    } |
    Sort-Object {
        $name = [System.IO.Path]::GetFileNameWithoutExtension($_.Name)
        $idx = $PriorityOrder.IndexOf($name)
        if ($idx -ge 0) { $idx } else { 100 }
    }, Name

if (-not $AllProjects -or $AllProjects.Count -eq 0) {
    throw "未在 $ScriptRoot 下找到任何 Buffalo.*.csproj 项目。"
}

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " BuffaloCore 批量打包 (.nupkg)" -ForegroundColor Cyan
Write-Host " 编译配置 : $Configuration"
Write-Host " 输出目录 : $ResolvedOutputDir"
Write-Host " 项目数量 : $($AllProjects.Count)"
Write-Host "============================================================" -ForegroundColor Cyan

$StartTime = Get-Date
$PackedList = New-Object System.Collections.Generic.List[string]

foreach ($proj in $AllProjects) {
    $projName = [System.IO.Path]::GetFileNameWithoutExtension($proj.Name)
    Write-Host "`n>>> 正在打包: $projName ..." -ForegroundColor Yellow

    & dotnet pack $proj.FullName `
        -c $Configuration `
        -o $ResolvedOutputDir `
        -p:GeneratePackageOnBuild=false `
        --nologo

    if ($LASTEXITCODE -ne 0) {
        throw "项目打包失败: $($proj.FullName) (ExitCode=$LASTEXITCODE)"
    }

    [xml]$csprojXml = Get-Content -LiteralPath $proj.FullName -Encoding UTF8
    $ver = ($csprojXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    $nupkgName = "$projName.$ver.nupkg"
    $PackedList.Add($nupkgName)
}

$Elapsed = (Get-Date) - $StartTime
Write-Host "`n============================================================" -ForegroundColor Green
Write-Host (" 全部打包完成！共 {0} 个包，耗时 {1:N1}s" -f $PackedList.Count, $Elapsed.TotalSeconds) -ForegroundColor Green
Write-Host " 输出目录: $ResolvedOutputDir" -ForegroundColor Green
Write-Host "------------------------------------------------------------"
foreach ($pkg in $PackedList) {
    $pkgFile = Join-Path $ResolvedOutputDir $pkg
    if (Test-Path -LiteralPath $pkgFile) {
        $kb = [Math]::Round((Get-Item -LiteralPath $pkgFile).Length / 1KB, 1)
        Write-Host ("  [OK] {0,-42} ({1} KB)" -f $pkg, $kb)
    } else {
        Write-Host ("  [?]  {0}" -f $pkg) -ForegroundColor DarkYellow
    }
}
Write-Host "============================================================" -ForegroundColor Green