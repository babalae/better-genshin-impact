# 用米游社观测枢（官方 WIKI）更新内置养成资料，发版前运行一次：
#   powershell -File Build\Scripts\update-cultivation-data.ps1
# 在现有文件上增量更新：列表全部刷新，词条页只读取新增的角色、武器和首领材料；想重新读取某个词条时，先从文件中删掉它那一行。
# 接口、标签和取法与程序内的 MihoyoWiki 相同；这里只摘取原始内容，怎么分类由程序的 CultivationData 决定。
# 角色、武器、圣遗物和养成材料的图片取自米哈游养成计算器，取法与程序内的 MihoyoCalculator 相同；其余素材和敌人的图片仍取自观测枢。
# 怪物材料与路线目录的对照表 monster-routes.json 由人工维护，不由本脚本生成。
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$output = Join-Path $repositoryRoot "BetterGenshinImpact\Resources\Cultivation\cultivation-data.json"

# 分类名称与列表接口的频道编号，与 WikiSection 相同
$sections = [ordered]@{ Characters = 25; Weapons = 5; Artifacts = 218; Materials = 13; Enemies = 6 }

# 下载一个地址并解析 JSON；接口返回 UTF-8，但没有在响应头中说明，需要自行解码
function Get-Json([string]$Url)
{
    $bytes = (Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 60).RawContentStream.ToArray()
    return [System.Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
}

# 请求养成计算器。没有来源页时返回 403；请求过快时会报“网络出小差了”，因此逐个请求，出错时等一会儿再试
function Invoke-Calculator([string]$Path, $Body)
{
    $request = @{ Uri = "https://api-takumi.mihoyo.com/event/e20200928calculate/$Path"; Headers = @{ Referer = "https://act.mihoyo.com/" }; UseBasicParsing = $true; TimeoutSec = 60 }
    if ($Body) { $request += @{ Method = "Post"; ContentType = "application/json"; Body = ConvertTo-Json $Body -Depth 6 -Compress } }
    foreach ($attempt in 1..4)
    {
        $result = [System.Text.Encoding]::UTF8.GetString((Invoke-WebRequest @request).RawContentStream.ToArray()) | ConvertFrom-Json
        if ($result.retcode -eq 0) { return $result.data }
        Start-Sleep -Seconds (2 * $attempt)
    }

    throw "养成计算器 $Path 请求失败：$($result.message)，没有写入文件。"
}

# 词条的图片是否已经取自养成计算器
function Test-CalculatorIcon($Entry) { return $Entry.icon -like "*/e20200928calculate/*" }

# 1. 读取现有资料；首次生成时从空白开始
$existing = if (Test-Path $output) { [System.IO.File]::ReadAllText($output) | ConvertFrom-Json } else { [pscustomobject]@{} }

# 2. 逐个分类刷新列表，保留已有词条的编号、材料、来源和日期
$data = [ordered]@{}
foreach ($section in $sections.Keys)
{
    $channel = $sections[$section]
    $entries = @{}
    if ($existing.$section)
    {
        foreach ($item in $existing.$section.PSObject.Properties)
        {
            $entries[$item.Name] = $item.Value | Select-Object id, icon, banner, release, tags, materials, source
        }
    }

    $list = (Get-Json "https://api-static.mihoyo.com/common/blackboard/ys_obc/v1/home/content/list?app_sn=ys_obc&channel_id=$channel").data.list[0].list
    if (@($list).Count -lt 50) { throw "$section 只查到 $(@($list).Count) 条，接口可能已经改变，没有写入文件。" }
    $seen = @{}
    $added = 0
    foreach ($item in $list)
    {
        $name = $item.title.Trim()
        if (-not $name -or $seen[$name] -or ($section -eq "Characters" -and $name.Contains("·"))) { continue }
        $tags = @()
        $filter = if ($item.ext) { ($item.ext | ConvertFrom-Json)."c_$channel".filter.text }
        if ($filter) { $tags = @($filter | ConvertFrom-Json | ForEach-Object { $_ }) }
        if ($section -eq "Materials")
        {
            $types = @($tags | Where-Object { $_ -like "道具类型/*" })
            $isMaterial = if ($types.Count) { @($types | Where-Object { $_ -match "素材|特产|食材|矿石" }).Count } else { $tags -contains "获取方式/地图探索" }
            if (-not $isMaterial) { continue }
        }

        $seen[$name] = $true
        if (-not $entries[$name])
        {
            $added++
            $entries[$name] = [pscustomobject]@{ id = [int]$item.content_id; icon = $null; banner = $null; release = $null; tags = @(); materials = $null; source = $null }
        }

        # 其余素材和敌人使用观测枢的图片，其他的在第 4 步补充
        if ($section -in "Materials", "Enemies" -and -not (Test-CalculatorIcon $entries[$name])) { $entries[$name].icon = $item.icon }
        if ($tags.Count) { $entries[$name].tags = $tags }
    }

    $data[$section] = $entries
    Write-Host "$section：$($entries.Count) 条，新增 $added 条"
}

# 3. 读取新词条的详细页面：角色和武器的材料，角色的横幅，首领材料和周本材料的获得方式
foreach ($section in "Characters", "Weapons", "Materials")
{
    foreach ($name in @($data[$section].Keys))
    {
        $entry = $data[$section][$name]
        $isMissing = if ($section -eq "Materials")
        {
            -not $entry.source -and $entry.tags -contains "道具类型/角色培养素材" -and
            ($entry.tags -contains "获取方式/首领敌人掉落" -or $entry.tags -contains "获取方式/征讨领域掉落")
        }
        else { -not $entry.materials -or ($section -eq "Characters" -and -not $entry.banner) }
        if (-not $isMissing) { continue }

        Write-Host "  读取 $name"
        $page = Get-Json "https://api-takumi-static.mihoyo.com/hoyowiki/genshin/wapi/entry_page?app_sn=ys_obc&entry_page_id=$($entry.id)"
        $components = @($page.data.page.modules | ForEach-Object { $_.components })
        $names = $components | Where-Object { $_.component_id -in "role_ascension", "role_talent", "equipment_growth_info" } |
            ForEach-Object { [regex]::Matches($_.data, '(?:"nickname":"|data-entry-name=\\")([^"\\]+)') } | ForEach-Object { $_.Groups[1].Value.Trim() }
        # 只保留资料中有的材料，去掉摩拉、经验书等；Select-Object -Unique 保持原来的顺序
        $entry.materials = @($names | Where-Object { $data.Materials[$_] } | Select-Object -Unique)
        $role = $components | Where-Object { $_.component_id -eq "role_base_info" } | Select-Object -First 1
        if ($section -eq "Characters" -and $role) { $entry.banner = ($role.data | ConvertFrom-Json).avatar_pc }
        $info = $components | Where-Object { $_.component_id -eq "material_base_info" } | Select-Object -First 1
        if ($section -eq "Materials" -and $info)
        {
            $entry.source = [System.Net.WebUtility]::HtmlDecode((($info.data | ConvertFrom-Json).materials.value -replace "<[^>]+>", "")).Trim()
        }

        Start-Sleep -Milliseconds 500
    }
}

# 4. 从养成计算器取得图片
# 4.1 角色和武器的列表直接带有图片。材料没有列表，把用到它们的角色和武器从 1 级试算到满级，结果中会列出；每种材料只试算一次
$planned = @{}
$plans = foreach ($section in "Characters", "Weapons")
{
    $path = if ($section -eq "Characters") { "v1/avatar/list" } else { "v1/weapon/list" }
    foreach ($item in (Invoke-Calculator $path @{ page = 1; size = 1000 }).list)
    {
        $entry = $data[$section][$item.name]
        if (-not $entry) { continue }
        $entry.icon = $item.icon
        $missing = @($entry.materials | Where-Object { $data.Materials[$_] -and -not $planned[$_] -and -not (Test-CalculatorIcon $data.Materials[$_]) })
        if (-not $missing.Count) { continue }
        foreach ($name in $missing) { $planned[$name] = $true }
        if ($section -eq "Weapons") { @{ weapon = @{ id = $item.id; level_current = 1; level_target = $item.max_level } } }
        else
        {
            $skills = @($item.skill_list | Where-Object { $_.max_level -gt 1 } | ForEach-Object { @{ id = $_.group_id; level_current = 1; level_target = $_.max_level } })
            @{ avatar_id = $item.id; element_attr_id = $item.element_attr_id; avatar_level_current = 1; avatar_level_target = $item.max_level; skill_list = $skills }
        }
    }
}

# 4.2 每次试算 8 个，一次太多接口会报错
$plans = @($plans)
for ($i = 0; $i -lt $plans.Count; $i += 8)
{
    Write-Host "  试算材料 $i / $($plans.Count)"
    $batch = @($plans[$i..([Math]::Min($i + 7, $plans.Count - 1))])
    foreach ($item in (Invoke-Calculator "v3/batch_compute" @{ items = $batch }).overall_consume)
    {
        if ($data.Materials[$item.name]) { $data.Materials[$item.name].icon = $item.icon }
    }
}

# 4.3 圣遗物列表只有单件，编号除以 100 相同的是一套；逐套查询名称和图片，全部补齐后停止
$needsArtifact = { @($data.Artifacts.Values | Where-Object { -not (Test-CalculatorIcon $_) }).Count -gt 0 }
if (& $needsArtifact)
{
    $pieces = (Invoke-Calculator "v1/reliquary/list" @{ page = 1; size = 1000 }).list
    foreach ($group in $pieces | Group-Object { [Math]::Floor($_.id / 100) })
    {
        if (-not (& $needsArtifact)) { break }
        $set = Invoke-Calculator "v1/reliquary/set?reliquary_id=$($group.Group[-1].id)"
        if ($set -and $data.Artifacts[$set.set_name]) { $data.Artifacts[$set.set_name].icon = $set.icon }
    }
}

# 4.4 计算器还没有收录的不使用观测枢的图片，程序显示名称首字。还没有角色用到的特产与矿物、食材一样，保留观测枢的图片
$required = @($data.Characters, $data.Weapons, $data.Artifacts | ForEach-Object { $_.GetEnumerator() }) +
    @($data.Materials.GetEnumerator() | Where-Object { $_.Value.tags -match "^道具类型/(角色.*素材|武器突破素材)$" })
$absent = @($required | Where-Object { -not (Test-CalculatorIcon $_.Value) })
foreach ($item in $absent) { $item.Value.icon = $null }
if ($absent.Count) { Write-Warning "养成计算器没有这些内容的图片：$($absent.Key -join '、')" }

# 5. 补充新角色首次祈愿的日期。观测枢没有文字资料，向 BWIKI 查询一次；取不到时新角色按词条编号排在最前，不影响使用
$undated = @($data.Characters.Keys | Where-Object { -not $data.Characters[$_].release })
if ($undated.Count)
{
    try
    {
        $query = [Uri]::EscapeDataString("[[分类:角色]]|?实装日期|limit=500")
        $results = (Get-Json "https://wiki.biligame.com/ys/api.php?action=ask&format=json&query=$query").query.results
        foreach ($name in $undated)
        {
            if ("$($results.$name.printouts.实装日期)" -match "(\d{4})年(\d\d)月(\d\d)日")
            {
                $data.Characters[$name].release = "$($Matches[1])-$($Matches[2])-$($Matches[3])"
            }
        }
    }
    catch { Write-Warning "没有取到角色的实装日期，可以稍后再运行一次：$($_.Exception.Message)" }
}

# 6. 每个词条写成一行，新的在前，便于查看两次生成的差异；没有内容的字段不写
$blocks = foreach ($section in $data.Keys)
{
    $lines = foreach ($item in $data[$section].GetEnumerator() | Sort-Object { -$_.Value.id }, Key)
    {
        $entry = [ordered]@{ id = $item.Value.id }
        if ($item.Value.icon) { $entry.icon = $item.Value.icon }
        if ($item.Value.banner) { $entry.banner = $item.Value.banner }
        if ($item.Value.release) { $entry.release = $item.Value.release }
        if ($item.Value.tags) { $entry.tags = @($item.Value.tags) }
        if ($item.Value.materials) { $entry.materials = @($item.Value.materials) }
        if ($item.Value.source) { $entry.source = $item.Value.source }
        "    " + (ConvertTo-Json $item.Key -Compress) + ": " + (ConvertTo-Json $entry -Compress -Depth 5)
    }

    "  `"$section`": {`n" + ($lines -join ",`n") + "`n  }"
}

# 7. 写成 UTF-8 无 BOM；PowerShell 5 会把尖括号等转义成 \uXXXX，还原后更易读
$json = "{`n" + ($blocks -join ",`n") + "`n}`n"
$json = [regex]::Replace($json, "\\u(003c|003e|0026|0027)", { param($match) [string][char][Convert]::ToInt32($match.Groups[1].Value, 16) })
New-Item -ItemType Directory -Force -Path (Split-Path $output) | Out-Null
[System.IO.File]::WriteAllText($output, $json, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "已写入 $output"
