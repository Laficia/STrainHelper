# 发布流程

`Laficia/STrainHelper` 仅保留 `main` 分支，仓库根目录 `pluginmaster.json` 仅保留 `LaficiaRepoNotice` 换源提示，不存放可安装插件条目。

正式订阅同时发布在主仓库 `Laficia/DalamudPlugins@main` 的两处地址：
- 独立单插件库链：`https://raw.githubusercontent.com/Laficia/DalamudPlugins/main/STrainHelper.json`（仅包含 S车助手）
- 统一主订阅库：`https://raw.githubusercontent.com/Laficia/DalamudPlugins/main/pluginmaster.json`

标准发版步骤：
1. 运行 `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Prepare-Release.ps1 -Repository Laficia/STrainHelper`，在 `obj/release-staging/v<版本号>` 下生成 `latest.zip`、`SHA256SUMS.txt`、`manifest.json` 和发布说明。
2. 在 `Laficia/STrainHelper` 创建标签 `v<版本号>` 的 Release，上传 `latest.zip` 与 `SHA256SUMS.txt`。
3. 将暂存 `manifest.json` 写入 `Laficia/DalamudPlugins` 的 `plugins/STrainHelper/manifest.json`，运行主库 `scripts/Sync-Feeds.ps1` 同步推送 `STrainHelper.json` 与 `pluginmaster.json`。
