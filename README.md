# 《蓝色星原：旅谣》伤害统计插件

**简体中文** · [English (US)](README.en-US.md)

[![总下载量](https://img.shields.io/github/downloads/AzurPromiliaPlugins/AzurPromilia_Damage_Plugin/total.svg)](https://github.com/AzurPromiliaPlugins/AzurPromilia_Damage_Plugin/releases)

## 简介

伤害统计是[《蓝色星原：旅谣》插件平台](https://github.com/AzurPromiliaPlugins/AzurPromilia_PacketParser)的插件。悬浮窗按伤害为玩家排名，将每名玩家的角色、奇波以及能够识别归属的召唤物合并为一行。通过战斗历史可回顾养成配置、动作时机和增益覆盖情况。

[养成配置截图](docs/images/build-overview.png) · [时间线截图](docs/images/combat-timeline.png)

退出战斗或切换地图时，伤害统计会结束当前战斗记录。缺少战斗状态数据时，如果连续 12 秒未记录到伤害，也会分隔战斗。服务器提供了目标的伤害通知时，伤害统计会以这些通知中的命中为准，同时将同一目标的战斗批次观测数据保留为估算值。没有服务器伤害通知的目标使用战斗批次伤害。

### 战斗历史

- **养成配置** 默认将每名玩家的卡片折叠显示。展开卡片后可查看角色和奇波的属性总值，头像徽标显示各单位的元素。奇波名称下方以四行两列显示因子，边框颜色对应品质。空格表示当时记录的配置中未填充对应槽位。队友卡片有六个装备槽，第一格显示灵子头像。点击槽位可查看物品详情。属性总值来自已采集的属性快照，或依据一整套属性模块按游戏规则计算。打开 **配置详情** 可查看属性来源、诊断数据以及所选时间段内较早的配置快照。属性采用游戏内的名称和单位。装备、灵子及其他来源各自分组显示。五个常规装备槽会显示装备属性，点击槽位可展开完整列表。采集到物品 ID 时，内置图录可提供装备基础属性。展开 **诊断数据** 可查看原始封包字段和标识符。

  ![养成配置界面，显示角色与奇波的属性总值、奇波因子和装备属性](docs/images/build-overview.png)

- 即使战斗记录中缺少队友的装备名称，仍可按部位显示已记录的属性和生效的套装加成。灵子等级可由已记录的属性推算，叠加等级可根据已装备的被动技能识别。能确定这两项时，灵子头像会显示相应数值。
- **时间线** 将每名玩家的三名角色及各自配对的奇波排列在六条动作轨道上。临时增益按受益对象分组显示在下方，区间条会显示名称及可用的效果描述。悬停某个动作，可查看执行时生效的增益。用 **时间缩放（倍）** 调整间距，用横向滚动条浏览战斗。拖过图表可选择时间范围，点击动作可跳转到 **事件记录** 中的对应条目。事件记录保留文本时间线，可按玩家、目标、名称或 ID 筛选。**动作**按来源和动作归类所选事件，并区分前台、后台和归属未明的伤害。每次施放伤害仅关联与已记录的动作起点共用同一个动作引用的命中。

  ![战斗时间线，显示角色与奇波的动作轨道以及带说明的增益区间条](docs/images/combat-timeline.png)

- **时间线**、**事件记录**、**动作**和**状态效果**各有独立的玩家筛选。三张文本表格会显示每行涉及的玩家。涉及两名玩家时，箭头从来源玩家指向目标玩家。
- **状态效果** 按增益、效果目标及来源合并已观测的生效区间。覆盖率以选中的战斗时段为分母。标为 **起止时间不完整** 的区间表示效果在记录开始前已经生效、在记录结束时仍生效，或被采集缺口截断。增益期间记录的伤害反映时间上的重合。
- **对比** 可同时打开两场战斗，并共用一个时间选择范围。可按开战、首次击破或已记录的通关时间对齐。没有相应标记的战斗从零开始。**伤害统计**在同一玩家行显示记录伤害和游戏报告的伤害。选择玩家可查看游戏提供的角色及奇波伤害总值。

### 历史存档

**导出**会写入一个 `.azurfight` ZIP，其中包含 UTF-8 编码的 `manifest.json`、`builds.jsonl` 和 `events.jsonl`。导出文件包含玩家名称和已观测的养成详情。需要时，64 位字段 ID 和单位 ID 会以十进制字符串存储。清单记录格式版本（当前为 1）、采集范围、图录修订版本和已观测伤害摘要。事件行记录封包时间戳、序号、方向及 ID。养成行记录每个时间戳下发生变化的玩家配置快照。记录是否完整取决于采集文件中实际包含的封包。

## 安装

1. 安装[《蓝色星原：旅谣》插件平台](https://github.com/AzurPromiliaPlugins/AzurPromilia_PacketParser)。伤害统计需要第 1 版托管插件清单 ABI。
2. 下载伤害统计的 Windows ZIP，并用同一版本的 `SHA256SUMS` 校验。确认来源可信后，在解压前运行 `Unblock-File -LiteralPath .\AzurPromilia_Damage_Plugin-<version>-win-x64.zip`，将 `<version>` 替换为实际下载的版本号。
3. 将 `AzurPromilia_Damage_Plugin.dll` 复制到插件平台的 `plugins` 目录，或使用 **添加 DLL…** 选择它。替换已安装的 DLL 前，请先停止本次采集或回放，并关闭插件窗口。

## 使用

- 勾选插件后，点击 **开始** 进行实时采集，或点击 **打开回放…** 查看已有的采集文件。要记录当前玩家的装备背包，请在登录游戏前启用插件。实时 **历史** 窗口会提示何时收到背包数据。
- 选中一名玩家后，点击 **详情** 可查看伤害来源、动作和目标，其中包括敌方目标。
- 用箭头按钮浏览本次会话中最多 32 场战斗。点击 **历史** 可打开存档，如有对应记录则直接定位到当前选中的战斗。
- 关闭悬浮窗即可隐藏它。取消勾选再重新勾选插件，可重新打开悬浮窗。

使用命令行回放时，请在插件平台的安装目录运行以下命令。回放默认输出 JSON 摘要，加上 `--plugin-windows` 可打开悬浮窗。

```powershell
.\AzurPromilia_PacketParser.exe --plugin AzurPromilia_Damage_Plugin --replay .\session.capture --plugin-windows
```

可回放使用混合数据来源的旧采集文件来重新计算伤害。

### 管理存档

历史存档保存在 `%LOCALAPPDATA%\AzurPromilia\DamageCounter\History`。可在启动程序前设置环境变量 `AZUR_DAMAGE_HISTORY`，以使用其他目录。实时采集和封包回放都会生成存档，既有记录可在 **历史** 中删除。点击 **刷新** 可读取新写入的事件。采集中断后仍可读取部分日志。早期存档可能含有压缩存储的效果索引，回放原始封包可恢复状态效果 ID 和命中与动作的关联。

要离线打开 **历史**，请在插件平台的安装目录中以标准用户权限打开 PowerShell，运行以下命令。

```powershell
'show' | .\AzurPacketPluginHost.exe .\plugins\AzurPromilia_Damage_Plugin.dll replay | Out-Null
```

用 **导出** 将战斗保存为 `.azurfight` 文件，再用 **打开文件** 查看。

### 自定义图片

角色、奇波、技能、装备和元素头像已内嵌在插件 DLL 中，发行版无需额外安装 `icons` 目录即可显示。如需替换某张图片，可将使用相同图录 ID 命名的 PNG 放入 DLL 旁的 `icons` 目录，例如 `hero-101010.png`、`kibo-500185.png`、`essence-10122.png` 或 `skill-10101012.png`。本地文件优先于内嵌图片。缺少图片时仍使用内置图形。

## 构建

需要 Windows x64、PowerShell 和 .NET Framework 4.x 的 x64 编译器。在伤害统计插件仓库根目录运行以下命令。

```powershell
.\build_plugin.ps1
python -B .\release\package.py
```

第一条命令将 DLL 输出到 `dist/`。可用 `-DistributionDirectory` 指定其他输出目录。第二条命令将 Windows ZIP、对应的源码 ZIP 及校验文件输出到 `dist/releases/<version>/`。伤害统计使用仓库内的 SDK 和本地化源码，可独立构建。清单接口由插件平台仓库维护。使用新的清单功能时，请更新仓库内的 SDK 副本，并在兼容的插件平台中测试 DLL。

### 测试

将插件平台仓库克隆到与伤害统计插件仓库并列的目录，或将 `AZUR_PARSER_SOURCE` 指向包含 `analyze_capture.py` 的目录。使用运行测试的 Python 解释器安装插件平台指定版本的 Protobuf 依赖。

```powershell
$env:AZUR_PARSER_SOURCE = (Resolve-Path ..\AzurPromilia_PacketParser).Path
python -m pip install -r (Join-Path $env:AZUR_PARSER_SOURCE 'requirements.txt')
python -B -m unittest discover -s .\tests
```

插件 DLL 包含悬浮窗、战斗统计模型、名称图录以及按收发方向区分的封包声明。模型从采集到的玩家数据、内置的国服和日服图录，以及已发布的地区译名中解析名称。`build_damage_catalog.py` 可依据指定版本的客户端表导出重新生成图录。运行 `python -B build_damage_catalog.py --build-equipment` 可刷新装备图录，运行 `python -B build_damage_catalog.py --build-labels` 可刷新养成界面的属性、装备、灵子和星赐标签。[界面语言和游戏术语（英文）](Localization/README.md)

悬浮窗的紧凑伤害条参考了 Kagerou 的设计。[Kagerou](https://github.com/hibiyasleep/kagerou)
