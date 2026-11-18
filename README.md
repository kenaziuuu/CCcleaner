# C 盘缓存清理器 v1.2

一个中文 Windows 桌面工具：先查看常见缓存占用和清理建议，再勾选需要清理的项目。

![合成数据界面示例](assets/preview.png)

## 使用

1. 双击 `C盘缓存清理器.exe`，等待只读扫描完成。
2. 点击 **级别** 或 **占用** 表头排序，再次点击切换升序、降序。占用按实际字节数比较。
3. 在“勾选建议项”中选择 **只勾选一级**、**只勾选二级** 或 **勾选一级和二级**；也可以逐项手动勾选。
4. 点击“清理所选”，核对确认窗口列出的目录后，点击“开始清理”。

批量勾选会替换全部已有勾选，范围包括被筛选隐藏的条目。排序、搜索不会丢失已有勾选；界面会提示隐藏的勾选数量。“取消全部勾选”会清空全部选择。

| 级别 | 识别范围 | 建议 |
| --- | --- | --- |
| 一级 | 图形/GPU/着色器缓存、创建与修改均超过 7 天的临时文件 | 优先考虑，缓存可能重新生成 |
| 二级 | 具有已知浏览器结构的网络资源、网页代码缓存 | 先退出对应应用，后续访问可能重新下载资源 |
| 三级 | pip、npm、NuGet HTTP、Gradle、Visual Studio C++ 智能提示缓存 | 停止相关构建后按需清理；离线工作时建议保留 |

“大目录参考”用于定位其他占用，只能查看和打开目录。该页禁用清理操作；大目录与缓存统计可能重叠，不能直接相加。

## 运行与编译

| 版本 | Windows | 如何启动 |
| --- | --- | --- |
| Windows x64 自带运行时版 | Windows 10 1607 及以上、Windows 11 的 x64 电脑 | 解压后双击 EXE，程序自带 .NET 10 桌面运行时 |
| 旧系统兼容版 | Windows 7 SP1、Windows 8.1、Windows 10 1607 及以上、Windows 11，x86 或 x64 | 使用系统里的 .NET Framework 4.8 或 4.8.1。如缺少，请安装微软提供的 4.8 运行时。保留 EXE 旁边的 .config 文件 |

两个版本在 Windows 11 上通过了运行与回归测试。旧系统一栏为目标兼容范围，尚未在对应 Windows 版本上实机复测。微软的系统要求和支持范围见 [.NET Windows 支持列表](https://learn.microsoft.com/zh-cn/dotnet/core/install/windows)和 [.NET Framework 版本说明](https://learn.microsoft.com/zh-cn/dotnet/framework/install/versions-and-dependencies#net-framework-48)。兼容版的运行时可从[微软下载](https://dotnet.microsoft.com/zh-cn/download/dotnet-framework/net48)。

源码在 `源码` 目录。编译需要 .NET 10 SDK，编译旧系统兼容版还需要 .NET Framework 4.8 引用程序集。

```powershell
& '.\源码\重新编译.ps1'
& '.\源码\重新编译.ps1' -Legacy
```

首次编译需要联网还原 SDK 构建依赖，之后可选 `-Offline` 使用本机已有缓存。程序运行时没有联网功能。

```powershell
& '.\源码\验证.ps1'
& '.\源码\验证.ps1' -Legacy
```

验证脚本会重新编译，并执行文件系统隔离测试、排序、分级勾选、界面状态等检查，结果位于 `test-results`。测试仅操作独立 GUID 沙盒，不执行真实缓存清理。目录连接测试使用 Windows API，无需管理员权限；测试路径所在磁盘应支持 NTFS 连接与硬链接。

## 清理规则

- 仅清理内置规则识别出的当前用户 C 盘缓存，不支持输入任意删除目录。
- 跳过目录连接、符号链接、云占位文件、硬链接、正在使用或无权限的文件。
- 删除前复核路径、文件大小、创建时间和修改时间，并核验打开文件的实际路径。扫描后变化的文件跳过。
- 旧临时文件中的常见文档、图片、录音录像、数据库、密钥及未完成下载伴随文件会保留。
- 即使在缓存目录中发现 Cookie、密码数据库、书签、网站本地存储、会话或密钥，也会保护这些项目。
- 不修改权限、不强行关闭其他应用，保留文件夹结构。
- 文件直接删除，**不进入回收站**；请在确认窗口核对清单。

这是一份常见缓存目录的统计，不是 C 盘完整空间分析。统计跳过连接目标、云文件、受保护目录和无法访问的内容。KB/MB/GB 按 1024 进制计算，显示文件逻辑大小；预计可清理量是上限，实际释放空间受文件占用、硬链接、压缩等因素影响。

扫描可以取消；达到文件数量上限时会返回部分结果。超过 24 小时或时间异常的扫描结果需要重新扫描。

## 记录与隐私

记录保存在当前账户的 `%LOCALAPPDATA%\CDriveCacheCleaner\Records`，可用“查看扫描 / 清理记录”打开。程序目录保持适合复制与分享。

自动保留最近最多 20 份扫描/清理记录，总量目标不超过 25 MB；单次逐文件清理记录约 5 MB 后改为保留汇总。记录包含本机文件名和路径，请避免主动公开这些记录。扫描只读取文件元数据，不读取文档内容。

## 分发

GitHub Releases 可分别上传自带运行时版和旧系统兼容版的 ZIP。打包时只放发布生成的 EXE、使用说明和对应版本的运行时文件。兼容版保留 EXE 旁的 .config 文件，自带运行时版附上 `licenses/` 中的 .NET 许可证与声明。源码保存在仓库中。

## 实现参考

- [Windows 文件打开与共享规则](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew)
- [文件句柄元数据](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfileinformationbyhandle)
- [句柄对应的实际路径](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlew)
- [通过文件句柄设置删除状态](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle)
