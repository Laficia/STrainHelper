# S车助手（S-Train Helper）

基于 [img02/HuntHelper](https://github.com/img02/HuntHelper) 拆分的《最终幻想 XIV》国服（卫月 API 15）纯绿色 S 怪车头辅助插件。

仅提供本地扫描与雷达、S/SS 车记录、车头带车、点位中心及触发人喊话，不包含自动寻路、自动跨服或自动传送。

## 安装

推荐仅添加单插件订阅库，库内只显示 **S车助手**：

```text
https://raw.githubusercontent.com/Laficia/DalamudPlugins/main/STrainHelper.json
```

或使用统一主订阅库（含全部插件）：

```text
https://raw.githubusercontent.com/Laficia/DalamudPlugins/main/pluginmaster.json
```

在国服卫月「设置 → 第三方插件库」中添加上面任一地址，刷新后搜索 **S车助手** 安装。首次使用请先停用 `RankA/S Helper` 或原版 `Hunt Helper`，避免 `/hh`、`/hhs` 等命令冲突。

## 常用命令

- `/hhs`：打开 S 车记录与带车窗口
- `/hh`：打开狩猎雷达地图与设置界面
- `/hhsn`：S 车列表下一站（标死当前选中并切换到下一只）
- `/hhbar`：切换宏悬浮工具条
- `/hhsc`：切换全服/本服 S 触发统计悬浮窗
- `/hhafk` / `/hhos` / `/hhss`：打开/切换点位中心（挂机点、狭缝、奇里格、SS 前置）
- `/hhtrigger`：发送或复制当前 S 车感谢触发人喊话
- `/hhc` / `/hhr`：计数器窗口 / 刷新点窗口
- `/hh1` `/hh2` `/hh1save` `/hh2save`：应用或保存地图窗口预设

更多操作说明见 [USER_GUIDE.zh-CN.md](USER_GUIDE.zh-CN.md)，最新安装包见 [Releases](https://github.com/Laficia/STrainHelper/releases)。

## 本地编译

需要 .NET 10 SDK 与国服 Dalamud API 15（默认读取 `%APPDATA%\XIVLauncherCN\addon\Hooks\dev`，可用 `-p:DALAMUD_HOME=...` 覆盖）：

```powershell
dotnet build HuntHelper.sln -c Release -p:Platform=x64
```

发布流程见 [scripts/PUBLISHING.md](scripts/PUBLISHING.md)。本插件采用 MIT 许可，详见 [LICENSE](LICENSE)。
