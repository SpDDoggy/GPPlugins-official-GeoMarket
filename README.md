# 扩展超市

在 GeoPreviewer 5 中查找、收藏、下载和管理扩展。

![扩展超市](assets/market.png)

## 使用

在设置窗口左侧点击「扩展超市」。

- 发现、官方、社区支持按名称、标签和插件 ID 搜索。卡片从索引中的 README 读取标题和简介，按内容高度排列。打开详情后可连续阅读功能、安装步骤和代码。左侧目录跟随滚动，点击章节可以直接跳转。
- 星形按钮仅保存本地收藏。详情里的 GitHub Star 在 Windows 默认安装位置检测 GitHub CLI。已登录时确认仓库后提交 Star。未安装或请求失败时打开仓库页面。
- 发现页按当前 GeoPreviewer 版本和插件 API 选择可用版本。可更新页只列出比本机版本新的兼容包，显示升级前后的版本号。已安装页保留本地扩展的启停、更新和卸载入口。
- 安装前核对 SHA-256、插件 ID、版本和包内 API 要求，再由宿主显示授权窗口。启用设置随设置窗口保存。
- 刷新使用 [目录索引](https://github.com/SpDDoggy/GeoPreviewer-PluginRegistry)。在线功能需要可匿名访问的索引及 Release 资源。刷新失败保留当前列表。
- 离线使用时把目录生成的 index.json 和对应 .gpplugin 放在安装目录的 resources/market 下。仅有内置索引时可手动选择同一哈希的包。应用优先读取离线目录，其次使用缓存及内置目录。

![按章节阅读空间分析](assets/details.png)

## 插件介绍

在 README 中使用一级标题命名插件，将一句简短的功能介绍单独写在第一行正文。二级标题会成为详情页的章节导航。列表和围栏代码块可以直接放在对应章节下。图片与外部链接可在项目仓库查看。

## 开发

需要 .NET 10、GeoPreviewer 5.0.3 的契约源码和 GeoPreviewer.Mcp.exe。面向两个版本分发时，使用较早的 5.0.3 契约编译，并在 5.0.3 和 5.1 上分别打开超市验证。传入的源码目录应为单独的构建副本。

```powershell
python build.py --source ../GeoPreviewer --host <GeoPreviewer.Mcp.exe>
dotnet run --project tests/CatalogTests.csproj -- ../GeoPreviewer-PluginRegistry/offline
```

生成文件位于 dist/1.1.0。作为随附插件时，将核验后的 GeoMarket-1.1.0.gpplugin 复制到宿主源码的 src/GeoPreviewer/Plugins/GeoMarket.gpplugin 再编译。宿主仅在打开窗口时加载随附包。用户显式信任并启用的同 ID 升级包可替换随附版本。

目录继续使用 schemaVersion 1。旧版读取每个 ID 只有一个版本的 plugins。新版优先使用完整的 releases 列表，列表缺失时读取 plugins。宿主版本包含下限、不含上限。若任一安装没有兼容版本，超市保留本地管理功能，隐藏相应的在线安装和更新入口。

[插件注册规范](https://github.com/SpDDoggy/GeoPreviewer-PluginRegistry) · [更新记录](CHANGELOG.md) · [图标来源](assets/NOTICE.md)
