# 扩展超市

在 GeoPreviewer 中查找扩展、阅读使用说明、管理安装和更新。

![扩展目录与空间分析详情](assets/market.png)

## 浏览扩展

打开「设置」中的「扩展超市」。在左侧按名称、作者、标签或插件 ID 搜索，也可以展开「已安装」「可更新」「我的收藏」。拖动两栏之间的分隔线调整宽度，双击分隔线恢复默认宽度。

选择扩展后，右侧显示概览、更新日志、历史版本和权限。概览读取对应版本标签的 README。点击章节目录可以跳转，点击图片可以放大。空间分析和网络分析还提供摩纳哥地图交互示例。GP 实机演示来自 GeoPreviewer 主仓库。

右上角的星形按钮只改变本机收藏。作者信息旁的 GitHub Star 操作独立于本机收藏。如果 Windows 已安装 GitHub CLI 并完成登录，确认仓库后才提交 Star。没有 CLI 或请求失败时可转到仓库页面。

## 安装与更新

选择「安装」或「更新」后，超市核对安装包摘要、插件 ID、版本和 API。用户在 GP 的安装窗口确认权限，授权默认不勾选。下载期间可以继续浏览其他扩展或取消下载。

右键点击扩展，或打开详情右上角的更多菜单，可下载、复制插件 ID、访问仓库或管理本地安装。通过左上角加号选择本地 .gpplugin。启用与停用设置随设置窗口保存。

## 版本兼容

GeoMarket 1.2.2 支持 GP 5.0.3 和 5.1。超市版本号和插件 API 版本号相互独立。

- GP 5.0.3 支持插件 API 1.1。支持独立面板计算进程的 GP 5.1 支持 API 1.2。
- 目录按当前宿主版本、最低 API 和必需能力选择兼容版本。宿主范围包含下限，不含上限。
- 「历史版本」可显示不兼容版本。仅在仓库发布但尚未收录的版本提供发布页链接，不提供安装按钮。回退兼容的旧版前需要确认。

![摩纳哥缓冲区示例](assets/details.png)

## 联网与离线

在超市左上角的设置中选择 Gitee，官方扩展优先从国内镜像下载。空间分析的大包会自动分卷下载和合并，完整性校验通过后才会打开授权窗口。社区扩展使用作者发布地址。旧客户端首次升级请使用默认 GitHub 源或从 Gitee 下载完整的 GeoMarket 插件包进行本地安装。

打开超市时先显示本地目录。联网刷新使用[扩展目录](https://github.com/SpDDoggy/GeoPreviewer-PluginRegistry)。正常浏览只读取静态文件，无需 GitHub 登录或访问令牌。点击状态栏的更新时间可查看目录生成时间。Star 和发布记录随目录同步，旧目录缺失的数据会留空。用户主动确认 GitHub Star 后的写入操作独立于浏览。

点击设置可以选择目录源或「仅使用离线缓存」。完整离线分发可将 index.json、details 子目录和对应的 .gpplugin 一起放入安装目录的 resources/market。图片与 GIF 另用本机缓存。加载优先级依次为离线目录、缓存、内置目录。

## 开发

插件作者可在版本标签的 README.md 中使用 Markdown 标题、列表、表格、代码块和图片。图片建议使用仓库相对路径。PNG、JPEG 和 GIF 文件上限为 16 MiB。图片及动图在进入可见区域时加载。

构建需要 .NET 10、GP 5.0.3 的契约源码副本和配套 GeoPreviewer.Mcp.exe。

~~~powershell
python build.py --source ../GeoPreviewer --host <GeoPreviewer.Mcp.exe>
dotnet run --project tests/CatalogTests.csproj -- ../GeoPreviewer-PluginRegistry/offline
~~~

输出目录为 dist/1.2.2。集成到 GP 5.1 时，将核验过的 GeoMarket-1.2.2.gpplugin 复制到 src/GeoPreviewer/Plugins/GeoMarket.gpplugin 再编译。GP 5.0.3 可直接安装独立插件包。测试命令可追加 --snapshot 和已生成的 catalog 目录以验证静态传输，追加 --live 以读取已发布的目录。

[插件注册规范](https://github.com/SpDDoggy/GeoPreviewer-PluginRegistry)　[更新记录](CHANGELOG.md)　[图标和数据来源](assets/NOTICE.md)
