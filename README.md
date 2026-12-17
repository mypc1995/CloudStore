<div align="center">

# 云存储管家 · CloudStore

**R2 / OSS / COS 存储桶可视化管理工具** —— 大文件分片上传、并行下载、预览、改名、删除

[![Release](https://img.shields.io/github/v/release/mypc1995/CloudStore)](https://github.com/mypc1995/CloudStore/releases/latest)
[![License](https://img.shields.io/github/license/mypc1995/CloudStore)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Windows](https://img.shields.io/badge/Windows-x64-0078D6?logo=windows&logoColor=white)](https://learn.microsoft.com/dotnet/core/install/windows)
[![C#](https://img.shields.io/badge/C%23-10-239120?logo=csharp&logoColor=white)](https://learn.microsoft.com/dotnet/csharp/)
[![自包含](https://img.shields.io/badge/%E5%85%8D%E5%AE%89%E8%A3%85-%E5%8D%95%E6%96%87%E4%BB%B6-106MB-orange)]()

[**下载 v1.3.0**](https://github.com/mypc1995/CloudStore/releases/tag/v1.3.0) ·
[使用说明](#快速上手) ·
[各厂商接入](#支持的存储) ·
[自己编译](#编译与发布)

</div>

> 作者 **mypc1995** · 完全免费、无广告、不联网上报、凭据只在本机使用

---

一个用 **C# / .NET 10 + WinForms** 写的 Windows 桌面工具：把对象存储当成本地文件夹来管理。
所有传输都按「大文件」场景设计——**分片上传、并行分片下载、实时进度、可取消、可重试**。

<div align="center">
<img src="docs/screenshot.png" alt="主界面" width="860">
</div>

<table>
<tr>
<td width="50%"><img src="docs/screenshot-settings.png" alt="设置窗口"></td>
<td width="50%"><img src="docs/screenshot-about.png" alt="关于窗口"></td>
</tr>
<tr>
<td align="center"><sub>设置窗口：切云厂商，字段跟着增减</sub></td>
<td align="center"><sub>关于窗口：版本、作者、配置位置、诊断信息</sub></td>
</tr>
</table>

<div align="center"><sub>截图取自本地假 S3 服务与样例配置，不含任何真实账号信息。</sub></div>

---

## 快速上手

1. 下载 [v1.3.0](https://github.com/mypc1995/CloudStore/releases/tag/v1.3.0)：
   - **安装版**：`CloudStore-1.3.0-Setup.exe`（33.6 MB，中文向导，可自选安装路径）
   - **免安装版**：`CloudStore-1.3.0.exe`（106.2 MB，自带运行时，解压即用）
2. 启动后点右上角 **设置**，先选「服务商」，再按[下表](#支持的存储)填对应字段。
3. 填完保存，程序会自动连接并列出桶里的对象；之后就能浏览、拖拽上传、下载、预览、改名、删除。

```powershell
# 校验下载的文件是否完整（SHA256.txt 里有对照值）
Get-FileHash -Algorithm SHA256 -Path 'CloudStore-1.3.0.exe'
```

> 免安装单文件版**首次运行**要把 .NET 运行时解压到临时目录（实测约 266 MB / 170 个文件），
> 3~5 秒内窗口不会出现，看着像没反应，第二次启动会快得多。卡住时看[排查指引](#双击没反应怎么办)。

## 功能

| 分类 | 能力 |
| --- | --- |
| 浏览 | 按前缀逐级浏览（1000 条/页）、点表头排序、当前页搜索、右侧对象详情、导出 CSV 清单 |
| 上传 | 多选文件、整个文件夹递归上传、**拖拽文件/文件夹直接上传**；超过阈值自动走 S3 分片上传（分片并发推送、失败重试、自动中止残留分片） |
| 下载 | 单个「另存为」或批量按原目录结构下载；大文件拆成多个字节范围**并发拉取**，先写临时文件再原子替换，不会留半截文件 |
| 预览 | 图片直接渲染、文本自动识别 UTF-8 / GB18030 / GBK / Big5 / Shift-JIS、二进制显示十六进制头部、内容与元信息双标签页、可在多个对象间前后翻阅 |
| 整理 | 单个/批量删除、删目录（展开前缀下全部对象）、1000 个一批、可中途取消、逐个兜底重试并列出失败项 |
| 其它 | 对象重命名（服务端复制 + 删除，失败自动退回下载/上传）、复制 Key / 公开链接、传输队列（进度、速度、剩余时间、取消、清除、重试、打开所在文件夹） |

**用起来更顺手的一些细节**

- 传输队列独立成面板，每条任务显示进度条、实时速度与剩余时间，可单独取消。
- 列表加了**隔行底色**与**排序箭头**，长列表不容易串行；类型列显示 `JSON` / `Markdown` 这类短名，不再是一长串 MIME。
- 详情面板是**表格式两列**，字段名固定宽度；数值双击即可复制，完整值在悬停提示里。
- 命令栏按「上传 / 对象操作 / 危险操作 / 其它」分成四组，删除单独隔开。
- 密钥只在勾选「本机记住」时保存，用 **Windows DPAPI（当前用户作用域）** 加密后写入配置文件。
- 配置与日志**默认放在程序所在目录**（装好后就是安装路径）：`settings.json` 与 `logs\`。整个目录可以整体拷走；该目录不可写时（例如装到 `C:\Program Files` 且以普通账户运行）自动退回 `%APPDATA%\R2Manager\`，实际路径在「关于」窗口和诊断信息里都能看到。
- 从旧版本升级时，程序第一次启动会自动把 `%APPDATA%\R2Manager\settings.json` **复制**一份到新目录，**密钥不用重新填**（DPAPI 熵固定不变，密文原样搬过去）。老目录里那份保留当备份。
- 单实例运行；窗口大小、分栏位置、传输面板可见性、最后浏览的目录都会记住。
- 异常会翻译成中文提示（如「签名不匹配」「桶不存在」「分片数据不完整」），并写入程序目录下的 `logs\`。
- 「关于」窗口里有一个 **复制诊断信息** 按钮：一次性收集系统版本、临时目录可写性、单文件解压缓存、当前端点与网络连通性，遇到「双击没反应」把这段发过来即可定位。

## 支持的存储

设置窗口顶部选「服务商」，下面的字段会跟着变。都走 S3 兼容接口，所以功能完全一致，差别只在接入参数：

| | Cloudflare R2 | 阿里云 OSS | 腾讯云 COS | 自建 / 私有 S3 |
| --- | --- | --- | --- | --- |
| Endpoint | 自动生成 `https://{AccountId}.r2.cloudflarestorage.com` | 自动生成 `https://s3.oss-{region}.aliyuncs.com` | 自动生成 `https://cos.{region}.myqcloud.com` | **手填**，如 `https://minio.example.com` |
| 要填的地域 | 固定 `auto` | `cn-hangzhou` 这类地域 ID | `ap-guangzhou` 这类地域 ID | 可留空，默认 `us-east-1` |
| 密钥字段 | Access Key ID / Secret Access Key | AccessKey ID / AccessKey Secret | SecretId / SecretKey | Access Key / Secret Key |
| 桶名 | 全局唯一 | 全局唯一，小写字母/数字/短横线，3~63 字符 | **必须带 APPID 后缀**，如 `mybucket-1250000000` | 自建那边的桶名 |
| 寻址方式 | 路径式（固定） | 虚拟主机式（固定） | 虚拟主机式（固定，2024-01-01 后新建的桶只支持这种） | **可选**，MinIO 默认路径式 |
| 公开域名 | 可填（如 r2.dev 或自绑域名） | 不需要 | 不需要 | 不需要 |

> 「公开域名」是 R2 特有的：它有现成的免配置公开地址（`*.r2.dev`）。阿里云 / 腾讯云 / 自建的公开链接由「桶名 + 端点」直接推导，所以界面上不显示这一项。

地域字段很宽容：填 `cn-hangzhou`、`oss-cn-hangzhou`，甚至直接粘控制台上的完整域名 `s3.oss-cn-hangzhou.aliyuncs.com`，程序都会自己归一化。

<details>
<summary><b>各厂商怎么拿凭据（点开看）</b></summary>

### Cloudflare R2

1. 控制台 → **R2 → Manage R2 API Tokens** → Create Account API Token（账号级，能列出所有桶）或 Create User API Token（只授权指定桶，更安全）。
2. 记下 **Access Key ID** 与 **Secret Access Key**，并复制页面上的 **Account ID**（32 位十六进制）。
3. 服务商选「Cloudflare R2」，填 Account ID / Access Key ID / Secret Access Key，桶名可手填或点「获取桶列表」。

### 阿里云 OSS

1. 控制台 → **RAM 访问控制 → AccessKey**，创建 AccessKey，并授予目标桶的 `oss:PutObject` / `oss:GetObject` / `oss:DeleteObject` / `oss:ListObjects` 权限。
2. 记下 **AccessKey ID** 与 **AccessKey Secret**。
3. 记下桶所在的**地域**（如 `cn-hangzhou`）。OSS **不支持跨地域访问**，端点与地域填错会直接报 `NoSuchBucket`。
4. 服务商选「阿里云 OSS」，填地域与两个密钥，桶名按 OSS 规则（小写、3~63 字符）。

### 腾讯云 COS

1. 控制台 → **访问管理 → API 密钥管理**，记下 **SecretId**、**SecretKey**，以及账号的 **APPID**。
2. 记下桶所在的**地域**（如 `ap-guangzhou`）。
3. 服务商选「腾讯云 COS」，填地域与两个密钥。桶名必须带 APPID 后缀（控制台创建时自动带上，直接复制即可）。

### 自建 / 私有 S3 兼容存储

MinIO、Ceph RGW、SeaweedFS、Garage 等只要兼容 S3 协议就能用：

1. 服务商选「自建 / 私有 S3 兼容存储」。
2. **Endpoint 必填**，写服务地址，例如 `https://minio.example.com`、`http://192.168.1.10:9000`——没配 TLS 的自建服务用 `http://` 开头即可。
3. 填 **Access Key** / **Secret Key**。
4. **地域**：大多数自建服务不校验，留空即可（默认按 `us-east-1` 签名）。
5. **寻址方式**：MinIO 默认选「路径式」（`minio.example.com/bucket/key`）；若服务配了虚拟主机式域名就选「虚拟主机式」（`bucket.minio.example.com/key`）。不确定先用路径式，报 404 再换。
6. 桶名填自建那边的桶名。

> 「获取桶列表」需要账号级权限。密钥只有对象级权限时会返回 403——**不影响任何实际功能**，直接在桶名框里手动填就行。

</details>

## 编译与发布

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)；打包安装包另需 [Inno Setup 6 或 7](https://jrsoftware.org/isdl.php)。

```powershell
# 一键编译 + 发布（自包含单文件 → dist\）
.\build.ps1

# 连安装包一起出（需要 Inno Setup；装在非默认位置时加 -ISCC "完整路径\ISCC.exe"）
.\build.ps1 -Installer

# 调试运行
dotnet run --project src\R2Manager\R2Manager.csproj
```

产物：

| 文件 | 大小 | 说明 |
| --- | --- | --- |
| `dist\云存储管家.exe` | 106.2 MB | 免安装单文件版，自带 .NET 运行时 |
| `dist\云存储管家-安装程序.exe` | 33.6 MB | 中文安装向导（Inno Setup，lzma2 压缩） |

<details>
<summary><b>手动 publish / 安装包的特点（点开看）</b></summary>

### 手动 publish

```powershell
# 免安装自包含（约 106 MB，目标机无需装 .NET）
dotnet publish src\R2Manager\R2Manager.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist

# 依赖运行时版（约 2 MB，目标机需装 .NET 10 Desktop Runtime）
dotnet publish src\R2Manager\R2Manager.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -o dist-fd
```

### 安装包的特点

- **中文向导**，安装路径可以自己选；默认落在 `%LOCALAPPDATA%\Programs\云存储管家`（免管理员权限，且该目录一定可写，配置就能放在安装目录里）。
- 开始菜单快捷方式 + 可选的桌面快捷方式 + 标准的「应用和功能」卸载项。
- 装到 `C:\Program Files` 这类受保护位置时，程序会自动把配置改存到用户目录，不会写不进去。
- 卸载**不删** `settings.json`（里面是用户已保存的密钥），需要彻底清除就手动删安装目录。

安装脚本在 `installer/云存储管家.iss`，中文语言文件在 `installer/ChineseSimplified.isl`（社区翻译）。

</details>

## 双击没反应怎么办

免安装单文件 exe 首次运行要解压运行时（见[快速上手](#快速上手)）。如果一直没有任何反应，按顺序排查：

1. **杀毒软件拦截**。国产杀软常直接隔离未签名程序。把 exe 加入白名单，或右键「还原」被隔离的文件。
2. **文件不完整**。重新下载，用随包附带的 `SHA256.txt` 核对。
3. **Windows 提示「已保护你的电脑」**（SmartScreen）。点「更多信息」→「仍要运行」。
4. **临时目录不可写**。程序要在临时目录解压运行时；被组策略限制或磁盘满时会失败。
5. **确认到底卡在哪**。打开 **关于 → 复制诊断信息**，把内容发过来，里面有系统版本、临时目录可写性、解压缓存状态和端点连通性。

程序本身也做了兜底：启动阶段的任何异常都会弹窗并写日志，不会再无声无息地退出。日志在程序目录下的 `logs\r2manager-YYYYMMDD.log`。

## 快捷键

| 按键 | 功能 | 按键 | 功能 |
| --- | --- | --- | --- |
| `Ctrl+U` | 上传文件 | `Delete` | 删除选中项 |
| `Ctrl+F` | 定位搜索框 | `Enter` | 打开目录 / 预览文件 |
| `Ctrl+R` / `F5` | 刷新当前目录 | `Backspace` | 返回上级目录 |
| `Ctrl+L` | 复制链接 | `Esc` | 清空搜索 |
| `←` / `→` | 预览窗口内切换对象 | | |

## 传输参数怎么调

在 **设置 → 传输** 中：

- **最大并发数**：同时进行的传输任务数（同时也是单个大文件内部的分片并发数）。默认 3；网络稳定、带宽富余可调到 6~8，注意各家的请求频率限制。
- **分片阈值 (MB)**：小于该值的文件走单次 PUT，大于则走分片上传。默认 16 MB。
- **分片大小 (MB)**：分片上传/下载的分块粒度。默认 16 MB；100 GB 以上的大文件可调到 64~128 MB 以减少请求数。
- **同名对象处理**：覆盖 / 跳过 / 自动改名（`xxx (1).ext`），可在「设置」里随时改。

## 项目结构

```
CloudStore/
├─ build.ps1                     一键编译 / 发布（-Installer 顺带出安装包）
├─ docs/
│  ├─ screenshot.png              主界面截图
│  ├─ screenshot-settings.png     设置窗口截图
│  ├─ screenshot-about.png        关于窗口截图
│  ├─ 发布介绍.md / 发布帖.md      对外文案
│  └─ 使用说明.txt                随发布包附带的上手说明
├─ installer/
│  ├─ 云存储管家.iss              Inno Setup 安装脚本（中文向导、可选安装路径）
│  └─ ChineseSimplified.isl       中文语言文件（社区翻译）
├─ tools/
│  ├─ mocks3/mock_s3.py           本地假 S3 服务：列举/上传/分片/Range/复制/删除，支持失败注入与 TLS
│  ├─ e2etest/                    端到端验证：直接引用生产 Core 代码跑上传/下载/删除与计数断言
│  │  ├─ run-e2e.ps1              一键：生成自签证书 → 起明文+TLS 服务 → 跑两套用例 → 收尾
│  ├─ uiprobe/                    UI 探针：直接打开设置/关于窗口，用于核对排版
│  │                               （含 selftest 界面自检与 layout 布局体检）
│  ├─ s3probe/                    S3 请求形状探针：拦截 SDK 原始请求，核对寻址/签名/分块编码
│  ├─ logo/                       Logo 生成器：矢量栅格绘制 + 多尺寸 ico
│  └─ pack-7z.py                  发布包打包脚本
└─ src/R2Manager/
   ├─ R2Manager.csproj
   ├─ app.ico                      应用图标（ApplicationIcon + 运行时按尺寸取用）
   ├─ Program.cs                   入口：单实例、DPI、编码提供程序、全局异常兜底
   ├─ Core/
   │  ├─ StorageService.cs         S3 端点封装（列举/元信息/下载/删除/复制/桶列表）
   │  ├─ StorageProvider.cs        各家云的差异表（端点/寻址/地域/字段名/桶名规则/公开链接）
   │  ├─ MultipartUploader.cs      分片上传（并发、重试、中止）
   │  ├─ ParallelDownloader.cs      并行范围下载（临时文件 + 原子替换）
   │  ├─ TransferManager.cs         传输队列与并发调度
   │  ├─ TransferQueue.cs           把上传/下载包装成队列任务
   │  ├─ PreviewLoader.cs           图片/文本/二进制预览与元信息
   │  ├─ StorageSettings.cs         配置模型与校验
   │  ├─ SettingsStore.cs           配置持久化（含旧目录迁移）
   │  ├─ AppPaths.cs                配置/日志目录解析（程序目录优先，不可写时退回用户目录）
   │  ├─ SecretProtector.cs         DPAPI 密钥保护
   │  ├─ FolderScanner.cs           本地目录递归扫描
   │  ├─ Humanize.cs                体积/速度/编码/MIME/安全文件名
   │  ├─ ProgressStream.cs          上传进度流包装（可定位，按最高水位计数）
   │  ├─ Diagnostics.cs             环境自检（临时目录/解压缓存/配置目录/端点连通性）
   │  ├─ AppInfo.cs                 作者信息 + 从程序集读取的版本号
   │  └─ ErrorInfo.cs               异常中文化与日志
   └─ UI/
      ├─ MainForm.cs                主窗口（列表、详情、命令栏、传输面板）
      ├─ SplitHost.cs               自绘左右分栏与分隔条（替掉会崩的 SplitContainer）
      ├─ TransferPanel.cs           传输队列面板
      ├─ PreviewForm.cs             预览窗口
      ├─ SettingsForm.cs            设置窗口（双栏、无滚动）+ 重命名对话框
      ├─ AboutForm.cs               关于窗口（版本 / 作者 / 配置位置 / 诊断信息）
      ├─ FlatButton.cs              自绘圆角按钮（Normal / Primary / Danger / Ghost）
      ├─ FlatControls.cs            圆角输入框、勾选框、下拉框
      ├─ UiEx.cs                    配色、字体缓存、控件工厂、状态指示器、应用图标取用
      └─ UiIcons.cs                 运行时绘制的 16×16 文件类型图标
```

## 实现要点

<details>
<summary><b>协议与传输（点开看）</b></summary>

- **统一走 S3 兼容协议**：三家公有云 + 自建存储都提供 S3 接口，所以传输、分片、预览、删除这些逻辑只有一份。差异全部收敛在 `Core/StorageProvider.cs` 一张表里：端点怎么拼、用哪种寻址方式、签名用哪个地域、凭据字段叫什么、桶名和公开链接各有什么规矩。
- **寻址方式按厂商切换**：R2 用 path-style（桶名在路径里）；OSS 与 COS 用 virtual-hosted（桶名在主机名里）；自建存储由用户选（MinIO 默认 path-style）。腾讯云 2024-01-01 后新建的存储桶彻底不支持 path-style，这条踩不得。
- **签名地域**：R2 固定 `auto`；OSS 用地域 ID（`cn-hangzhou`）；COS 用地域 ID（`ap-guangzhou`）；自建默认 `us-east-1`。
- **分片上传**：单文件分片数上限 10000，超过时自动放大分片尺寸；每片独立重试 3 次；任一环节失败都会 `AbortMultipartUpload`，避免残留分片计费。
- **并行下载**：按 `并发数 × 4` 计算块大小（4~64 MB），多路 `Range` 请求分别 seek 写入同一个文件；每块重试 3 次；成功后才 `File.Move` 覆盖目标。
- **内存控制**：分片上传用 `ArrayPool<byte>` 按并发数分配缓冲，不会把整个文件读进内存。
- **对象 key 安全**：下载落盘时逐段清洗路径（非法字符、`.` / `..`、Windows 保留名、超长名），杜绝路径穿越。
- **SDK**：`AWSSDK.S3 3.7.511.8`（新版自定义模型 API）。

</details>

<details>
<summary><b>⚠️ 接 R2 / OSS 必须的两个 SDK 设置（别删）</b></summary>

R2 和阿里云 OSS **都不实现 aws-chunked 流式签名**，AWS SDK 默认就会用它，所以下面两处缺一不可：

1. **HTTPS 端点要关掉载荷签名**（`MultipartUploader` 里单次 PUT 和 `UploadPartRequest` 各一处）
   否则请求头是 `x-amz-content-sha256: STREAMING-AWS4-HMAC-SHA256-PAYLOAD`，服务端直接返回
   `501 STREAMING-AWS4-HMAC-SHA256-PAYLOAD not implemented`，**所有上传全挂**。
   注意这是**逐请求**属性，`AmazonS3Config` 上没有对应开关，只能设在请求对象上。

   > **明文端点（`http://`）不能关**：SDK 明确禁止「未签名载荷 + 明文传输」，
   > 带上 `DisablePayloadSigning` 会直接抛 `AmazonClientException` 拒绝发送。
   > 所以程序按端点协议自动切换——HTTPS 用未签名载荷，明文走标准流式签名（真 S3 会剥掉分帧壳）。

2. **`AmazonS3Config.RequestChecksumCalculation / ResponseChecksumValidation = WHEN_REQUIRED`**
   否则 SDK 3.7.5xx 会追加柔性校验和尾部，报 `STREAMING-...-PAYLOAD-TRAILER not implemented`；
   只关载荷签名仍会变成 `STREAMING-UNSIGNED-PAYLOAD-TRAILER`，一样被拒。**两个必须一起设。**

另外 `ProgressStream` 必须保持可定位（`CanSeek/Seek/Position` 全部透传）：SDK 靠它判断能否预读计算哈希。
它的进度按**位置最高水位**计——SDK 有可能先把载荷整段读一遍算哈希再回退重发，
按增量累加的话同一段字节会被算两遍，界面进度会冲到 200%。

</details>

<details>
<summary><b>离线验证工具（点开看）</b></summary>

接入形状、界面排版、端到端行为都能离线核对，不联网、不需要真实账号：

```powershell
# 请求形状：寻址方式、签名地域、有没有误用 aws-chunked
dotnet run --project tools\s3probe\s3probe.csproj -c Release

# 界面自检：下拉切厂商后字段显隐、保存值、公开链接构造、排版有无裁切
dotnet run --project tools\uiprobe\uiprobe.csproj -c Release -- selftest

# 端到端：本地假 S3 + 明文/TLS 两套件跑上传/下载/删除/分片/失败计数断言
pwsh -File tools\e2etest\run-e2e.ps1
```

假 S3 服务支持按键名注入失败（`fail-delete` / `fail-upload` / `fail-forbidden` / `fail-batch`），
用来验证「删除时成功数 = 请求数 − 失败数」「失败清单精确到键」这类容易算错的地方。

</details>

## 已知限制

- 需要对象级权限的 API（改名用的 `CopyObject`）在只读密钥下不可用，此时会自动退回「下载 + 上传 + 删除」方案，大文件会较慢。
- **自建存储若使用私有 CA 或自签证书**，程序目前无法连接（SDK 侧没有暴露证书信任的入口）；请改用公有信任的证书。
- 预览不支持 HEIC/AVIF 等系统未注册解码器的格式，也不渲染 SVG；这类文件会提示改用下载或系统程序打开。
- 分页按 1000 条/页读取，搜索只作用于当前页。
- 单文件上传进度基于已读取字节，服务端最终确认会有几秒延迟。
- 「获取桶列表」调用的是 S3 的 `ListBuckets`，**需要账号级权限**。只有对象级权限的密钥会返回 403；此时桶名可以直接手动输入，不影响上传下载。
- 阿里云 OSS 的分片 ETag 计算方式与 S3 不同，跨云校验时不能直接比对 ETag。

## 许可

[MIT](LICENSE)　© 2026 mypc1995

本工具是个人作品，与 Cloudflare、阿里云、腾讯云等厂商无隶属或赞助关系。各产品名称与相关商标归其各自所有者所有。
