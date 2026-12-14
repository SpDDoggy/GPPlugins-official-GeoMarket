# 扩展超市

在 GeoPreviewer 5 中查找、收藏、下载和管理扩展。

![扩展超市](assets/market.png)

## 使用

在设置窗口左侧点击「扩展超市」。

- 发现、官方、社区支持按名称、标签和插件 ID 搜索。卡片从索引中的 README 读取标题和简介，按内容高度排列。打开详情后可连续阅读功能、安装步骤和代码。左侧目录跟随滚动，点击章节可以直接跳转。
- 星形按钮仅保存本地收藏。详情里的 GitHub Star 在 Windows 默认安装位置检测 GitHub CLI。已登录时确认仓库后提交 Star。未安装或请求失败时打开仓库页面。
- 安装前核对 SHA-256、插件 ID 和版本，再由宿主显示授权窗口。启用设置随设置窗口保存。未上架的旧插件仍可本地安装、更新和卸载。
- 刷新使用 [目录索引](https://github.com/SpDDoggy/GeoPreviewer-PluginRegistry)。在线功能需要可匿名访问的索引及 Release 资源。刷新失败保留当前列表。
- 离线使用时把目录生成的 index.json 和对应 .gpplugin 放在安装目录的 resources/market 下。仅有内置索引时可手动选择同一哈希的包。应用优先读取离线目录，其次使用缓存及内置目录。

![按章节阅读空间分析](assets/details.png)

## 插件介绍

在 README 中使用一级标题命名插件，将一句简短的功能介绍单独写在第一行正文。二级标题会成为详情页的章节导航。列表和围栏代码块可以直接放在对应章节下。图片与外部链接可在项目仓库查看。

## 开发

需要 .NET 10、支持 `marketplace.dialog` 的 GeoPreviewer 5 源码和对应的 GeoPreviewer.Mcp.exe。早期 dev 宿主仍可使用原有的扩展功能。GeoMarket 依赖新对话框契约，不能单独为旧宿主添加设置入口。

```powershell
python build.py --source ../GeoPreviewer --host <GeoPreviewer.Mcp.exe>
dotnet run --project tests/CatalogTests.csproj -- ../GeoPreviewer-PluginRegistry/offline
```

生成文件位于 dist/1.0.1。作为随附插件时，将核验后的 GeoMarket-1.0.1.gpplugin 复制到宿主源码的 src/GeoPreviewer/Plugins/GeoMarket.gpplugin 再编译。宿主仅在打开窗口时加载随附包。用户显式信任并启用的同 ID 升级包可替换随附版本。

[插件注册规范](https://github.com/SpDDoggy/GeoPreviewer-PluginRegistry) · [更新记录](CHANGELOG.md) · [图标来源](assets/NOTICE.md)
