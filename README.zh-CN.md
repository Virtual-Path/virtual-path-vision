<p align="center">
  <a href="README.md">English</a> | <a href="README.zh-CN.md">中文</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/logo-dark.png"/>
    <img src="docs/brand/logo.png" alt="Virtual Path Vision" width="280"/>
  </picture>
</p>

<p align="center">
  <strong>智能表面检测、3D 视觉与 PLC 控制 —— 一个开源 Windows 机器视觉工作台。</strong>
</p>

<p align="center">
  <a href="https://github.com/Virtual-Path/virtual-path-vision/releases/latest">
    <img src="https://img.shields.io/github/v/release/Virtual-Path/virtual-path-vision?style=for-the-badge&label=Download%20for%20Windows&logo=windows&logoColor=white&color=0A84FF&labelColor=0D1117" alt="下载最新 Windows 版本"/>
  </a>
</p>

<p align="center">
  <img src="docs/images/demo.gif" alt="动态演示：经典视觉、表面检测、3D 视觉与闭环决策" width="880"/>
  <br/>
  <sub><b>3D 视觉</b> → <b>表面缺陷</b> → <b>PLC 配方与报警</b> · 12 秒演示 · 内置 3D 演示场景与 PLC 仿真器</sub>
</p>

<p align="center">
  <img src="https://img.shields.io/github/v/release/virtual-path/virtual-path-vision?style=flat-square&label=release" alt="release"/>
  <img src="https://img.shields.io/github/stars/virtual-path/virtual-path-vision?style=flat-square" alt="stars"/>
  <img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=.net" alt=".NET 8"/>
  <img src="https://img.shields.io/badge/OpenCV-5-5C3EE8?style=flat-square&logo=opencv" alt="OpenCV 5"/>
  <img src="https://img.shields.io/badge/3D-Vision-0A84FF?style=flat-square" alt="3D Vision"/>
  <img src="https://img.shields.io/badge/PLC-S7%20%C2%B7%20Modbus%20RTU-0A84FF?style=flat-square" alt="PLC"/>
  <img src="https://img.shields.io/badge/tests-943%20passed-3FB950?style=flat-square" alt="tests"/>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4?style=flat-square" alt="Windows"/>
  <img src="https://img.shields.io/badge/license-GPL--3.0-blue?style=flat-square" alt="License"/>
</p>

<p align="center">
  <a href="#功能特性">功能</a> ·
  <a href="#3d-视觉">3D 视觉</a> ·
  <a href="#plc-配方与报警">PLC</a> ·
  <a href="#基准测试与智能检测-cli">基准</a> ·
  <a href="https://github.com/Virtual-Path/virtual-path-vision/issues/8">路线图</a> ·
  <a href="#快速开始">快速开始</a> ·
  <a href="#技术栈">技术栈</a>
</p>

## 亮点

<p align="center">
  <img src="docs/images/16_3d_vision.png" alt="3D 视觉" width="860"/><br/>
  <sub><b>3D 视觉</b> — 深度图转点云、ROI 裁剪与滤波、RANSAC 平面拟合、ICP 配准、网格工具与表面匹配。</sub>
</p>

<p align="center">
  <img src="docs/images/17_plc_recipe_alarm.png" alt="PLC 配方与报警" width="860"/><br/>
  <sub><b>PLC 配方与报警</b> — 内存仿真器 / S7.NetPlus / Modbus RTU、配方下发回读、M10 握手、报警解析与心跳。</sub>
</p>

---

## 功能特性

### 一览

| 方向 | 能力 |
|---|---|
| **表面检测** | 双尺度 OpenCV 5 划痕/点状/低对比污渍检测；产线 ROI、NG 证据 PNG 与稳定判定。 |
| **Agentic 复检** | 对不确定工件调整灵敏度/对比度重新检测；每一步工具调用写入 JSONL，最终给出 pass / reject / quarantine / escalate。 |
| **3D 视觉** | 从 Virtual-Path-Core 或本地文件读取深度；交互式点云查看、ROI/滤波、聚类、RANSAC 平面、ICP 配准、网格化与表面匹配。 |
| **PLC 与工业通信** | 协议无关的配方/报警层，DB1/DB2 + M10 握手，内存仿真器、S7.NetPlus（可选 CPU 型号）与 Modbus RTU 适配器；同时支持 Modbus TCP（U16/U32/F32、字节序、批量点表）、OPC UA（用户名认证、安全策略/模式、批量读取、订阅）、可配置的 PASS/NG/RECHECK 结果点位绑定（M20 位 + 订单号/SN 字）和 MES 上报。 |
| **可行性验证、实时相机与多相机** | CameraBridge HTTP 实时源适配器（内参、16 位深度 PNG→毫米、RGB JPEG、MJPEG 配对及重试/重连；已对接真实 `VirtualPathCore.CameraBridge --serve` 进程验证）、通过 **质量可行性** 页面或回环 `POST /api/v1/feasibility` 输出契约 v1 质量可行性报告（含证据与产物 JSON）、带实时状态（在线/离线/重连/错误、FPS、最近帧、错误信息）的 **多相机** 注册表/管理器，以及 **PLC 结果点位绑定** 对话框（PASS/NG/RECHECK → PLC 点位，发布 + 回读）。见 [可行性验证说明](docs/FEASIBILITY.md)。 |
| **系统集成** | 本地回环 REST + OpenAPI 3 + SSE 结果流、通用 Webhook、无第三方依赖的 MQTT 3.1.1 发布器（JSON 或 Sparkplug B protobuf DDATA）及 JSONL 审计日志，均有无界面测试覆盖。 |
| **多云服务** | 对象存储支持 AWS S3、阿里云 OSS、腾讯云 COS、华为云 OBS、Cloudflare R2、Backblaze B2、DigitalOcean Spaces、Wasabi、GCS（S3 HMAC）、MinIO/自定义 S3 与 Azure Blob SAS；NG 告警推送支持钉钉、企业微信、飞书/Lark、Slack、Teams 与通用 Webhook；云视觉推理支持 KServe v2/Triton 与通用 JSON。带真实健康检查与无界面测试。 |
| **平台** | .NET 8 WPF 桌面应用，明暗主题、中英文界面、条码/二维码、多云证据链路与 943 项回归断言（含 11 项中英文 `.resx` 本地化一致性校验；20 项针对真实 Core CameraBridge 的实机断言，需本机存在 `virtual-path-core`；37 项真实 NModbus TCP 从站回环的 PLC 结果绑定断言、17 项 CameraBridge 浸泡与多相机压测断言、20 项真实 App 资源/主题下的 STA 离屏 WPF 界面冒烟（面板/对话框/主窗口，中英文切换））。 |

### 完整功能列表

- **双信号源** – 本地 USB 摄像头（可选设备序号）、网络 IP 摄像头（RTSP / RTMP / HTTP MJPEG，支持协议下拉或直接粘贴完整 URL）或录像/图片序列回放（目录内 PNG/JPG/TIFF/WEBP 按文件名排序）
- **人脸检测** – OpenCV 5 DNN 检测器（YuNet ONNX），绘制检测框、5 个面部关键点与置信度
- **12 种处理模式** – Canny、Sobel、Laplacian、二值化、轮廓、QR/条码、颜色检测、模板匹配、形状识别、特征点匹配、图像增强、表面缺陷
- **表面检测** – 在产线 ROI 内运行双尺度 OpenCV 5 划痕/点状/污渍检测，输出 NG 证据图与经过稳定判定的产线结论
- **QR / 条码** – 实时解码二维码与一维条码（EAN/UPC/Code128/Code39），画面直接显示识别结果
- **颜色检测** – 基于 HSV 的 9 种预设颜色检测与目标计数，支持点击画面直接取色
- **模板匹配** – 加载模板图像，在实时画面中定位并显示匹配分数
- **形状识别** – 颜色感知 Canny 边缘 + 闭合边缘环内孔洞轮廓 + 凸包多边形逼近/圆形度分类 + 内部边缘密度过滤，自动分类圆形、矩形、三角形、五边形、多边形并忽略文字标签、二维码与装饰线
- **特征点匹配** – ORB 特征点 + RANSAC 单应矩阵，抗旋转、缩放变化
- **图像增强** – CLAHE 直方图均衡 + 非锐化掩模，改善低对比度画面
- **视频录像** – 优先 MP4/H.264（`avc1`），回退 `mp4v`/MJPG，仍不可用时自动回退 AVI/MJPG；帧率取实时信号源
- **截图** – 将当前帧保存为 PNG 图片
- **网络摄像头** – 通过 IP Webcam 类应用连接手机摄像头
- **双语支持** – 内置中文与英文，运行时一键切换
- **明暗双主题** – Apple 风格卡片界面，运行时切换主题（含"跟随系统"）与可折叠侧边栏
- **AI 主动感知** – YOLO 目标检测、卡尔曼多目标跟踪与数字孪生叠加（需自行提供 `.onnx` 模型，仓库不含模型）。可选 `<模型>.onnx.json` / `<模型>.manifest.json` 清单提供自定义类别表、输入尺寸与阈值；`AI.Backend` / `AI.Target` 选择 OpenCV DNN 后端（OPENCV/CUDA/INFERENCE_ENGINE/VKCOM）与目标设备（CPU/OPENCL/CUDA 各变体）
- **多云服务** – 对象存储支持 AWS S3、阿里云 OSS、腾讯云 COS、华为云 OBS、Cloudflare R2、Backblaze B2、DigitalOcean Spaces、Wasabi、Google Cloud Storage（S3 HMAC）、MinIO / 自定义 S3 兼容网关与 Azure Blob 容器 SAS（真实 PUT 上传、列表、预签名/SAS URL、连通性健康检查、MP4/AVI 录像按源扩展名与 MIME 上传、规范化报告键）；NG 告警推送支持钉钉、企业微信、飞书/Lark、Slack、Microsoft Teams 或通用 Bearer Webhook（钉钉/飞书加签、国内平台业务错误码校验）；云视觉推理支持 KServe v2 / Triton / OVMS 或通用 JSON 端点，使用当前预览画面（NCHW RGB 预处理、top-1 标签/置信度、可选 API Token）。保留 AWS IoT Core（必须设备证书 + 私钥）与 Lambda 调用。详见[云服务说明](docs/CLOUD.md)
- **工业互联** – Modbus TCP（U16 / U32 / F32 及 ABCD/BADC/CDAB/DCBA 字序、批量区段、多寄存器写入）、OPC UA 客户端（匿名或用户名/密码、安全策略/模式、批量读取、订阅）、串口 / TCP 条码枪，以及 CSV/SQLite 报工导出
- **系统集成层** – 本地回环 REST + OpenAPI 3 + Server-Sent Events、通用 HTTP Webhook、MQTT 3.1.1 发布器（JSON 或 Sparkplug B protobuf DDATA）、统一 camelCase 结果 Schema 与 JSON Lines 审计日志；详见[系统集成接口](#系统集成接口rest--openapi--sse--webhook--mqtt--审计日志)
- **PLC 配方/报警层** — 协议无关的 `IPlcClient`、S7 风格 DB1/DB2 布局、M10 握手、内存仿真器与测试（S7.NetPlus 与 Modbus RTU 适配器、Industrial 页 PLC 卡片已包含并本地化；Snap7 本地联调待接入；见 [协议说明](docs/PLC_PROTOCOL.md)）
- **可行性验证、CameraBridge 实时源、PLC 结果绑定与多相机** — `CameraBridgeClient` 读取 Core 的 `/cam1/intrinsics`、`/cam1/depth`（16 位 PNG → 毫米）、`/cam1/rgb` 与 `/cam1` MJPEG 流，带重试/退避、断线重连与状态跟踪（并针对 Core 手写服务器“提前关闭连接”导致 .NET HTTP 响应被重置的问题提供裸请求行回退传输）；`FeasibilityValidator` 用确定性合成样本、带标注数据集目录或实时 CameraBridge 帧运行表面缺陷检测流程，生成带证据的契约 v1 报告并通过 `POST /api/v1/feasibility`（及列表/查询）暴露；`InspectionPlcBinding` + `PlcResultPublisher` 把 PASS/NG/RECHECK 写入可配置 PLC 点位（默认 M20.0–M20.3）并可附带订单号 / SN 字与回读（在内存仿真器与真实进程内 Modbus TCP 从站回环 `ModbusTcpPlcClient` 上均已验证）；`CameraRegistry` + `MultiCameraManager` 持久化相机定义并并发运行按相机路由、故障隔离的会话，并提供真实 Core 浸泡与 4–8 路假相机压测。**WPF 界面**：侧栏新增 **可行性** 页（`质量可行性`：合成 / CameraBridge 实时 / 数据集三种来源的表单、运行/取消、可行徽标、检出率/误报率/最小可检尺寸、缺陷类型明细、证据文件“打开”、保存报告 JSON，并与 REST 共享同一服务）与 **多相机** 页（`多相机`：注册表编辑与 JSON 持久化、启动/停止、实时状态/FPS/最近帧/错误列表）；Industrial 页 PLC 卡片新增 **结果绑定…** 按钮，打开 PLC 结果点位绑定对话框（PASS/NG/RECHECK + 就绪锁存/订单号/SN 的可编辑点位表，发布结果与回读，使用当前连接的 PLC 或内置内存模拟器）。由 `LiveCameraBridgeTests` 与 `scripts/verify-live-camerabridge.ps1` 对接真实 Core `CameraBridge --serve --scene inspection-line` 进程验证；另有离屏 STA WPF 运行时冒烟 `UiSmokeTests` 与 `scripts/verify-camerabridge-load.ps1` 进行更长的浸泡/压测。见 [可行性验证与多相机说明](docs/FEASIBILITY.md)
- **3D 视觉** — 从 Virtual-Path-Core（`/cam1/depth`、`/cam1/rgb`、`/cam1/intrinsics`）、本地文件、图片序列、PLY/PCD 点云和 OBJ/STL 网格获取数据；可拾取点的交互式 3D 点云视图；带畸变校正的深度图转点云；包围盒/球体/位姿 ROI；中值/双边深度滤波、体素降采样、统计/半径离群点滤波；欧氏连通域聚类与单簇选择；RANSAC/多平面拟合、点到平面距离统计与平面坐标系；主成分/特征粗配准 + 点到点/点到面 ICP、多视角配准与融合；Delaunay/深度网格/Surface Nets 隐式重建、网格平滑、补洞与 PLY/PCD/OBJ/STL 导出；OpenCV 与 ROS `camera_info` YAML 标定导出；多模板 3D 表面匹配、模型存取（`.sm3d`）与 ICP 精化。见 [3D 视觉说明](docs/3D_VISION.md)
- **自适应布局** – 窄窗口自动堆叠；2K/4K 屏清晰（PerMonitorV2 DPI）
- **图片分析** – 加载静态图片并应用完整处理流水线
- **实时统计** – FPS、处理耗时、人脸/轮廓计数

---

## 处理模式效果

下表中的效果图均由应用自身使用内置合成测试素材生成（`TestImages/test_scene.png`；人脸检测使用 `TestImages/face_sample.png`）。

<table>
  <tr>
    <td align="center"><b>Canny 边缘检测</b><br/><img src="docs/images/02_canny.png" width="360"/></td>
    <td align="center"><b>轮廓检测</b><br/><img src="docs/images/03_contour.png" width="360"/></td>
  </tr>
  <tr>
    <td align="center"><b>二值化</b><br/><img src="docs/images/04_binary.png" width="360"/></td>
    <td align="center"><b>形状识别</b><br/><img src="docs/images/05_shape.png" width="360"/></td>
  </tr>
  <tr>
    <td align="center"><b>颜色检测（红色）</b><br/><img src="docs/images/06_color.png" width="360"/></td>
    <td align="center"><b>QR / 条码识别</b><br/><img src="docs/images/07_qr.png" width="360"/></td>
  </tr>
  <tr>
    <td align="center"><b>模板匹配</b><br/><img src="docs/images/08_template.png" width="360"/></td>
    <td align="center"><b>特征点匹配（ORB）</b><br/><img src="docs/images/09_feature.png" width="360"/></td>
  </tr>
  <tr>
    <td align="center"><b>图像增强（CLAHE + 锐化）</b><br/><img src="docs/images/10_enhance.png" width="360"/></td>
    <td align="center"><b>人脸检测</b><br/><img src="docs/images/11_face.png" width="360"/></td>
  </tr>
</table>

---

## 3D 视觉

左侧栏点击 **3D** 进入面板；完整操作流程、API 与测试说明见 [docs/3D_VISION.md](docs/3D_VISION.md)。

1. **示例场景** – 生成 192×144 合成深度图（地面 + 三个工件）。
2. **加载深度图 / 加载彩色图** – 读取深度图片（16-bit 灰度 PNG/TIFF/BMP，毫米）和可选 RGB 图像；填写 `fx/fy/cx/cy`、深度比例及可选畸变参数 `k1,k2,p1,p2`。
3. **联动 Virtual-Path-Core** – 启动 Core 虚拟相机（`dotnet run --project VirtualPathCore.CameraBridge -- --serve --port 8080`），填入 `http://127.0.0.1:8080`，点击 **从 Core 获取深度帧** 或勾选 **Core 实时刷新（约 1 帧/秒）**；面板读取 `/cam1/depth`（16-bit PNG，毫米）、`/cam1/rgb`（JPEG）与 `/cam1/intrinsics`（JSON）。
4. **显示与交互** – 左键旋转、滚轮缩放、右键平移、双击复位；单击点云读取该点 XYZ 坐标。
5. **点云处理** – ROI 包围盒/球体/位姿/Z 范围提取；中值/双边深度滤波；体素降采样；统计/半径滤波；欧氏连通域聚类与单簇选择；RANSAC/多平面拟合、距离统计与平面坐标系；主成分/特征粗配准 + 点到点/点到面 ICP；多视角配准与融合。
6. **网格与导出** – Delaunay 三角化或 Surface Nets 隐式曲面重建、Laplacian 平滑、边界孔洞填补；导出 PLY 点云、OBJ/STL 网格。
7. **3D 表面匹配** – 创建/加载表面模型（`.sm3d`），调节采样体素/特征半径/内点距离/最低得分，在模型库中匹配并以绿色叠加最佳位姿；也可运行内置演示。

---

## PLC 配方与报警

**Industrial** 页面提供协议无关的 PLC 卡片，用于配方下发、回读、报警和心跳操作。内存布局、握手时序、适配器和测试见 [docs/PLC_PROTOCOL.md](docs/PLC_PROTOCOL.md)。

- **协议：** `In-memory Simulator`、`S7 (S7.NetPlus)`、`Modbus RTU`。
- **内存布局：** DB1 存 16 个配方字（`RecipeId`、`Version`、14 个参数）；DB2 存 8 个报警字；`M10.0–M10.3` 为 Request / Ack / Complete / NG，`M10.4` 为心跳。
- **安全与状态：** 回读校验、超时重试、NG 不重试、配方单飞、报警解析和中英文标签。
- **仿真器专用：** `Simulate NG` 与 `Seed Test Alarm` 让完整流程无硬件也能测试。

---

## 使用流程

1. **选择信号源** – 选择"本地摄像头"、"网络视频流"或"录像回放"
2. **配置** – 网络模式输入 IP 地址和端口；回放模式点"浏览…"选择录像文件
3. **连接** – 建立视频流连接或开始回放
4. **选择模式** – 从 12 种处理算法中选择一种
5. **处理** – 实时处理 + 人脸检测，实时显示 FPS 和处理耗时
6. **调整** – 微调 Canny 阈值并应用（Canny / 轮廓模式）
7. **扫描 / 检测 / 匹配** – 将摄像头对准二维码、彩色物体、形状或已加载的模板
8. **保存** – 随时截图或录制视频
9. **加载图片** – 从图片文件离线分析

所有处理均在后台线程异步执行，UI 始终保持流畅。

---

## 使用手机作为摄像头

1. 在手机上安装 **IP Webcam**（Android）或同类应用
2. 确保手机与电脑在同一 Wi-Fi 网络
3. 启动应用并记录 URL（如 `http://192.168.1.100:8080/video`）
4. 在本应用中：
   - 信号源选择 **"网络视频流"**
   - 输入 IP 和端口
   - **路径**填 URL 里最后那一段（上例是 `/video`；VirtualPath-Core 的虚拟相机是 `/cam1`）
   - 点击 **连接**

应用会自动拼接 MJPEG URL 并开始拉流。

> 路径不能留空。不同设备的路径段不同（`/video`、`/cam1`、`/stream`…），
> 填错会收到 404，表现是"连不上"而不是任何明确报错。

---

## 使用录像回放调参

产线缺陷往往难以复现，先跑录像回放最容易定位阈值问题。

1. 信号源选择 **"录像回放"**
2. 点 **"浏览…"** 选择录像文件（支持 mp4 / avi / mkv / mov / wmv / m4v，也支持图像序列目录）
3. 按需设置：
   - **FPS** – 回放节流帧率。留空则采用录像自带的帧率。设为 0 表示不节流（会以最快速度播完，通常不需要）
   - **循环** – 勾选后播到末尾自动从头继续
4. 点 **连接**，面板右侧显示 `当前帧 / 总帧数` 与进度条

回放与实时采集走同一套处理链路，因此检测模式、阈值、录制、截图等行为完全一致。

> 回放模式不需要任何外部服务。若要复现"3D 引擎当虚拟相机"的场景，
> 改用"网络视频流"，地址填 `127.0.0.1`、端口填引擎服务的端口（如 8080）。

---

## 产线统计与 MES 上报

左侧导航 **"工业"** → 顶部是产线统计卡片。

**默认不启用**。编排层会引入计数与 MES 上报这类有外部副作用的行为，
必须由用户显式打开。

| 控件 | 含义 |
|---|---|
| **启用** | 打开才参与采集链 |
| **稳定帧数** | 连续 N 帧结论一致才判定（默认 3） |
| **检测区域 ROI** | 勾选后只统计区内目标。**建议保持勾选** |
| **ROI X/Y/W/H** | 检测区像素坐标，需按相机标定 |
| **MES 网关** | 网关地址（默认 `http://localhost:9090`）。留空 = 只本地统计，不联网 |
| **MES 工单 ID** | MES 中的数字工单主键 `workOrderId`，`CreateQualityRecordDTO` 必填 |
| **MES 账号** | 用于 `POST /api/auth/login` 的用户名与密码；密码只保存在内存 |

### 为什么稳定判定不做多数投票

连续 N 帧一致才出结论，而不是对窗口内的结论做多数投票。产线的**时序本身
携带信息**：结论跳变意味着遮挡、失焦或运动模糊，此时多数票反而会把
瞬时的错误结论固化下来。

### 为什么 ROI 重要

不勾选时，背景墙上与工件同色的诱饵色块、地面的网格线都会满足 HSV 阈值
被当成工件。端到端实测 150 帧虚报 76 件，而场景里只有 4 件在循环；
勾选后降到 18 件。

**漏检同样是静默的** —— ROI 填错不会有任何提示，只是良率悄悄变了。

ROI 的几何基准是引擎场景的 `DemoScene.InspectionX` / `InspectionHalfWidth`
（检测工位位于世界坐标 X=0、半宽 0.75）。默认的 `(360,180,560,280)` 对应
**1280×720** 画幅；换分辨率或换相机必须重新标定。输入非法时会回退到
默认值而不是报错：填错会让真实工件被判为区外，同样是静默漏检。

### MES 网关协议

对接 [virtual-path-mes](https://github.com/Virtual-Path/virtual-path-mes)
的 `mes-gateway`（默认端口 **9090**）。要点：

- 路径 `/api/quality/**` 由网关以 `StripPrefix=1` 转发到 `mes-quality`
- **必须带 `Authorization: Bearer <JWT>`**。网关 `JwtAuthGlobalFilter` 的
  白名单只有 `/api/auth/login`、`/api/auth/register`、`/actuator/**`，
  quality 路径不在其中，缺令牌一律 401
- **登录与自动刷新**：`POST /api/auth/login` 提交 `{username, password}`，返回
  `Result<Map>`，其中 `data.token` 是 JWT。客户端把令牌缓存在内存中，遇到 401
  （MES 默认 JWT 有效期 24 小时）自动重新登录一次并重放原请求；登录 4xx 后短暂冷却，
  避免触发网关登录限流（5 次/分钟/IP）。密码与 JWT 不落盘、不写入日志
- 上报体字段与 `CreateQualityRecordDTO` 一致（**camelCase**）：
  `sn` / `workOrderId` / `checkType` / `checkResult` / `defectType` / `defectDesc` …
  - `workOrderId` **必填**（MES 中的数字工单 ID；登录后可调用
    `/api/quality/workorder-options` 查看候选工单）
  - `checkType` **必填**且限定 `IPQC|FQC|OQC|巡检|首检|终检`
  - `checkResult` 取 `PASSED` / `FAILED`
  - 字符串按 DTO 的 `@Size` 截断（`sn` 100、`workOrderNo`/`defectType` 50、
    `defectDesc`/`remark` 500）——超长会让 `@Valid` 失败返回 400
- 建记录 `POST /api/quality/record` 返回 `Result<Long>`；
  放行 / 剔除是 `POST /api/quality/record/{id}/pass` 与
  `POST /api/quality/record/{id}/fail?reason=...`
- **业务失败仍返回 HTTP 200**，只靠响应体的 `code` 区分。本应用解析
  `{code, message, data, timestamp}`：`code != 200` 判为 Rejected 且不重试，
  只有 5xx 与网络异常才进重试队列

上报全程不阻塞采集线程——网关不可达时实测 150 帧耗时 346ms（2.31ms/帧）。

> **尚未实测**：对运行中的 `virtual-path-mes` 全栈（MySQL + Redis + auth + quality + gateway）
> 的端到端联调。登录/刷新与上报流程已用本地假网关的无界面测试覆盖。MES 演示账号
> （`admin/admin123`、`wangwu/admin123`）在正式环境必须修改密码；账号需具备
> `quality:create` 权限。密码与 JWT 明文仅驻留内存，不落盘、不进日志。

### 系统集成接口：REST / OpenAPI / SSE / Webhook / MQTT / 审计日志

产线每稳定判定一件工件就生成一条带 Schema 版本的结果事件，并扇出到已启用的接口，全程不阻塞采集线程。相关配置位于 `appsettings.json` 的 `Integration` 段（启动时读取一次）。完整参考：[docs/INTEGRATION.md](docs/INTEGRATION.md)。

统一事件（`schemaVersion: "1.0"`、camelCase JSON、UTC ISO-8601 时间戳）：

```json
{
  "eventId": "b5cdfdbf0a1b4bdeaefbf6ec1b26924b",
  "timestampUtc": "2026-12-20T08:30:15+00:00",
  "schemaVersion": "1.0",
  "deviceId": "LINE-VISION-01",
  "source": "production-line",
  "sn": "SN-2026-001",
  "passed": true,
  "verdict": "PASS",
  "stableFrames": 3,
  "confidence": 0.97,
  "defectType": null,
  "defectDesc": null,
  "passedCount": 10,
  "failedCount": 2,
  "yieldRate": 0.8333333333333334,
  "workOrderId": 42
}
```

**本地回环 REST + OpenAPI 3 + SSE** — 默认开启，监听 `http://127.0.0.1:8099`（`Integration.Api.Port`），仅回环访问，无需管理员 URL ACL。若 `Integration.Api.Token` 非空，除健康检查与 OpenAPI 外均需 `Authorization: Bearer <token>`。

| 路由 | 鉴权 | 用途 |
|---|---|---|
| `GET /api/v1/health` | 公开 | 存活检查、服务版本、Schema 版本 |
| `GET /openapi.json`（及 `/api/v1/openapi.json`） | 公开 | OpenAPI 3.0.3 文档，含 `InspectionResultEvent` Schema |
| `GET /api/v1/status` | 配置 Token 时需 Bearer | 版本、结果总数、最新事件 ID |
| `GET /api/v1/results/latest` | 配置 Token 时需 Bearer | 最新一条（尚无结果返回 404） |
| `GET /api/v1/results?limit=N` | 配置 Token 时需 Bearer | 最近结果，最新在前（`1..200`，默认 20） |
| `GET /api/v1/events` | 配置 Token 时需 Bearer | SSE 流：`event: result`，含 `id:` 与 `data:` JSON；每 15 秒 `: ping` 心跳 |
| `POST /api/v1/feasibility` | 配置 Token 时需 Bearer | 用 `FeasibilityRequest` JSON 运行质量可行性验证，返回契约 v1 `FeasibilityReport`（响应头含 `X-Feasibility-Id` 与 `Location`） |
| `GET /api/v1/feasibility?limit=N` | 配置 Token 时需 Bearer | 最近可行性运行，最新在前（`{count, items:[{id, storedAtUtc, report}]}`，`1..50`，默认 20） |
| `GET /api/v1/feasibility/{id}` | 配置 Token 时需 Bearer | 按运行 id 返回存储的 `FeasibilityReport` JSON（不存在返回 404） |

```bash
curl http://127.0.0.1:8099/api/v1/results/latest
curl -N -H "Authorization: Bearer <token>" http://127.0.0.1:8099/api/v1/events
curl -X POST http://127.0.0.1:8099/api/v1/feasibility -H "Content-Type: application/json" \
  -d '{"scenarioId":"scn_inspection_line","sampleCount":40,"seed":123,"algorithmProfile":"surface-defect-v1"}'
```

可行性验证请求、样本来源、报告字段以及 PLC 结果绑定/多相机 API 详见 [`docs/FEASIBILITY.md`](docs/FEASIBILITY.md)。

**通用 HTTP Webhook** — 设置 `Integration.Webhook.Url`（http/https）和可选 `Integration.Webhook.Token`。每件工件 POST 事件 JSON（`Content-Type: application/json`，可选 `Authorization: Bearer <token>`），超时 5 秒。

**MQTT 3.1.1 发布器**（`Integration.Mqtt`）— 无第三方依赖、QoS 0、每次事件一条连接、可选 TLS（系统证书校验）；用户名/密码只放在 MQTT CONNECT 报文中，不写日志。

| 配置项 | 含义 |
|---|---|
| `Enabled`、`Host`、`Port`、`UseTls` | Broker 连接（端口默认 1883） |
| `Username`、`Password`、`ClientId` | MQTT 凭据/身份（在 `appsettings.json` 中配置时保存在该文件） |
| `Protocol` | `json`（默认）或 `sparkplug_b` |
| `TopicPrefix` | JSON 主题：`{TopicPrefix}/{event.deviceId}/result`（`event.deviceId` 取自 `Integration.DeviceId`，为空时回退机器名） |
| `GroupId`、`EdgeNodeId`、`DeviceId` | Sparkplug B 主题：`spBv1.0/{GroupId}/DDATA/{EdgeNodeId}/{DeviceId}`（使用 `Mqtt.DeviceId`） |

- **JSON 模式**：发布完整事件 JSON。
- **Sparkplug B 模式**：发布 protobuf `Payload`（`timestamp`、`seq`、`metrics`），指标含类型：`eventId`、`deviceId`、`source`、`sn`、`passed`、`verdict`、`stableFrames`、`confidence`、可选 `defectType`/`defectDesc`、`passedCount`、`failedCount`、`yieldRate`、可选 `workOrderId`。目前只实现 DDATA 数据报文，**未实现** NBIRTH/DBIRTH 出生证书、STATE 与指令订阅。

**审计日志**（`Integration.Audit`）— 默认开启，后台线程把应用日志写成 JSON Lines（`{"timestampUtc":"…","level":"INFO","message":"…"}`），默认路径 `%LOCALAPPDATA%/VirtualPathVision/audit.jsonl`（`Path` 支持 `%环境变量%`；设 `Enabled: false` 可关闭）。

**尚未实现（需要厂商 SDK / 硬件 / 更大范围）：** OPC UA Server、GenICam / GigE Vision / USB3 Vision / ONVIF / RealSense / OpenNI 相机栈、EtherNet/IP / PROFINET / 三菱 MC Protocol / 欧姆龙 FINS / 倍福 ADS / SECS-GEM、glTF/ROS 2 数据交换、TensorRT / Triton 推理服务，以及 Windows 事件日志 / Syslog / OpenTelemetry 导出。真实 MQTT Broker 与安全 OPC UA 服务器尚未在 CI 中实测——协议代码目前由本地假 HTTP/TCP 端点与单元测试覆盖。

### 多云服务

**云服务**页面已从原来的 AWS 单一路径扩展为多云服务（完整说明：[`docs/CLOUD.md`](docs/CLOUD.md)）：

- **对象存储** — AWS S3、阿里云 OSS（`aliyun-oss`）、腾讯云 COS（`tencent-cos`）、华为云 OBS（`huawei-obs`）、Cloudflare R2、Backblaze B2、DigitalOcean Spaces、Wasabi、Google Cloud Storage（S3 HMAC）、MinIO / 自定义 S3 兼容网关及 Azure Blob 容器 SAS。点击“初始化全部”会先执行真实健康检查，通过后才显示“已连接”。上传覆盖 JPEG 截图、录像（扩展名/MIME 按源文件推导，如 `.mp4` → `video/mp4`）和规范化 JSON 报告。
- **NG 告警推送** — 钉钉、企业微信、飞书/Lark、Slack、Microsoft Teams 与通用 Bearer Webhook。钉钉/飞书支持可选 HMAC-SHA256 加签；钉钉/企业微信/飞书即使 HTTP 200 也会检查业务错误码。“发送告警”会推送当前模式与计数摘要。
- **云视觉推理** — 支持 KServe v2 / Triton / OVMS（OpenCV 预处理为 NCHW FP32 RGB 张量、解析 top-1 标签/置信度、可选 Bearer Token）或通用 JSON 端点（`{model, image_base64, image_mime}`）。“运行云推理”使用当前预览画面。
- **保留的 AWS 专用能力** — IoT Core 现在必须提供设备证书与私钥（已移除无法通过认证的无认证回退）；Lambda 调用与 benchmark/CloudFormation dry-run 路径保留。

所有云端 HTTP/SDK 路径均由 `CloudTests` 通过假 HTTP Handler 覆盖；CI 中不连接真实云账号或推理服务，生产前请先验证凭据与端点。

### 配合 3D 引擎当虚拟相机

从上游 [Virtual-Path-Core](https://github.com/Virtual-Path/virtual-path-core) 仓库启动；`VirtualPathCore.CameraBridge` 项目位于该仓库根目录：

```bash
git clone https://github.com/Virtual-Path/virtual-path-core.git
cd virtual-path-core
dotnet run --project VirtualPathCore.CameraBridge -- --serve --port 8080 --scene inspection-line
```

在本应用中：信号源选 **"网络视频流"**，IP `127.0.0.1`、端口 `8080`、
**路径 `/cam1`**，点连接。加上 `--scene inspection-line` 即使用下图中的工厂产线场景
（其他预设：`palletizing`、`bin-picking`、`assembly`、`measurement`、`surface-defect`）；
省略则使用带动画的演示产线。

引擎侧日志会显示 `[serve] client connected: <地址>` 与
`[serve] streaming... frame N`。若看到 `[serve] rejected /xxx (only /cam1 is served)`
刷屏，说明路径填错了。

<p align="center">
  <img src="docs/images/12_engine_virtual_camera.png" alt="3D 引擎当虚拟相机" width="820"/>
  <br/>
  <sub>VirtualPath-Core 的 <code>inspection-line</code> 场景实时推流进本应用：传送带、多类工件、
  检测龙门架、控制柜与机械臂。状态栏显示 <code>Connected</code> 与源地址
  <code>http://127.0.0.1:8080/cam1</code>；左下角的坐标轴是引擎自己画的
  叠加层 —— 正是它表明画面是渲染出来的三维场景，而不是真实镜头。</sub>
</p>

### 桌面端的表面检测

表面检测器不是独立演示：它以第 12 种处理模式 **"表面缺陷 / Surface Defect"**（索引 11）进入桌面应用，评测跑的代码就是产线上跑的代码。

- 支持任意信号源，包括 3D 引擎的 `/cam1` MJPEG 流。
- 复用产线卡的 ROI，只检查工位区域，避免把墙面、传送带背景当成工件。
- 灵敏度 0.20–0.95（默认 0.60）。结果卡显示 `NG Scratch score=0.53 findings=1 focus=39 7.8 ms`。
- 产线计数使用固定跟踪签名 `"surface"`，结论通过显式 `PieceVerdict` 传入；连续 3 帧一致才计数，因此 OK→NG 翻转不会重复计为新工件。
- **保存 NG 证据**只在工件跃迁到 NG 时写一张标注图，不是每帧都写。默认目录 `%LOCALAPPDATA%\VirtualPathVision\surface-evidence`，可用 `VPV_EVIDENCE_DIR` 覆盖。
- 未找到工件或失焦的帧只显示提示，既不计合格也不计不合格。

<p align="center">
  <img src="docs/images/14_surface_camera.png" alt="实时 MJPEG 流上的表面检测" width="820"/>
  <br/>
  <sub>实测 <code>127.0.0.1:8098/video</code>：左为原始帧，右为检测叠加（<code>NG Scratch score=0.53</code>）。
  同一套配置可直接填引擎的 <code>/cam1</code>；这里用本地 MJPEG 测试源是为了不启动引擎也能复现。</sub>
</p>

<table>
  <tr>
    <td align="center"><b>模式、灵敏度与结果卡</b><br/><img src="docs/images/13_surface_inspection.png" width="400"/></td>
    <td align="center"><b>落盘的 NG 证据图</b><br/><img src="docs/images/15_surface_evidence.png" width="400"/></td>
  </tr>
</table>

> **故意保留的失败案例：** 数据集样本 `0401`（真值为 *scratch*）被分成两个碎片并判成
> **Spot**，score 0.33。这正是技术报告 §8.3 记录的类别混淆，现在同样出现在操作员界面上，
> 没有被 API 层藏起来。

---

## 基准测试与智能检测 CLI

仓库里还带了一条无界面（headless）的评测与代理复检闭环，让检测质量可以被测量，而不是只靠口头保证：

- **`VirtualPathVision.Inspection`** —— 双尺度 OpenCV 5 缺陷检测（划痕、点状、低对比污渍）、图像质量指标、复检代理、证据渲染。
- **`VirtualPathVision.Benchmark`** —— 命令行：`dataset`、`eval`、`agent`、`probe`、`aws`、`all`。
- **`infra/template.yaml`** —— S3 证据湖 + Lambda 聚合 + CloudWatch + SNS。

```powershell
# 数据集 → 评测 → 代理闭环 → AWS dry-run
dotnet run --project VirtualPathVision.Benchmark -- all

# 真实 AWS（先部署 infra/template.yaml）
dotnet run --project VirtualPathVision.Benchmark -- aws
```

在 800 张合成工件上实测（种子 `20261026`）：**精确率 100.00 %、召回率 86.00 %、
F1 92.47 %、p95 13.75 ms（102 FPS）**；**34.5 %** 的工件在最终动作前触发过一次
由视觉结果驱动的复检，代理闭环与标注一致率 **92.88 %**。经典图像工具另有确定性合成回归
（形状分类、HSV 色相环绕、ORB/RANSAC 内点校验、条码上采样与旋转、人脸尺寸过滤、Sobel 方向无关性）。

延伸阅读：[技术报告](docs/TECHNICAL_REPORT.md) ·
[架构图](docs/ARCHITECTURE.md) ·
[基准测试结果](artifacts/README.md) ·
[AWS 部署](infra/README.md)。

---

## 已知限制

- **开摄像头时关窗最多约 1 秒**。这是采集循环停止等待的上界——采集线程
  可能正阻塞在后端的 `Read()` 里，来不及看到停止标志。循环能及时退出时
  通常几十毫秒。**不会再出现永久卡死**。
- **物理摄像头（MSMF）未做端到端验证**。以上结论基于录像回放与网络流。
  MSMF 的 `Read()` 阻塞特性不同，若关窗偶发变慢请优先怀疑它。
- **产线卡片的计数不做持久化**，重启后从零开始。

---

## 项目结构

```
├── VirtualPathVision/               # 应用工程
│   ├── App.xaml / App.xaml.cs       # 应用入口、DI 容器、全局异常兜底
│   ├── MainWindow.xaml / .cs        # 主界面、导航与事件编排
│   ├── SettingsWindow.xaml / .cs    # 设置窗口（语言 + 主题）
│   ├── PlcResultBindingWindow.xaml / .cs # PLC 结果点位绑定对话框（PASS/NG/RECHECK 点位表、发布与回读）
│   ├── ThemeService.cs              # 明/暗/跟随系统 主题切换
│   ├── TranslationService.cs        # i18n 单例服务（INotifyPropertyChanged）
│   ├── UserSettings.cs              # user_settings.json 的加锁 + 原子读写
│   ├── AppConfig.cs                 # AI / AWS / Integration 配置段强类型绑定
│   ├── AppLogger.cs                 # 日志服务（单例，封送到 UI 线程）
│   ├── app.manifest                 # PerMonitorV2 DPI 感知
│   ├── appsettings.json             # 工业互联 / AI / AWS / Integration 参数（启动时读取一次）
│   ├── Resources/
│   │   ├── Strings.resx             # 中文资源（回退语言）
│   │   └── Strings.en.resx          # 英文资源
│   ├── Themes/
│   │   ├── LightTheme.xaml          # Apple 风格浅色配色 + 控件样式
│   │   └── DarkTheme.xaml           # Apple 风格深色配色 + 控件样式
│   ├── Views/                       # 每页一个 UserControl
│   │   ├── CameraPanel.xaml / .cs   # 首页：采集、预览、截图/录像
│   │   ├── ProcessingPanel.xaml / .cs   # 12 种处理模式 + 阈值
│   │   ├── AIPanel.xaml / .cs       # YOLO 检测、跟踪、数字孪生
│   │   ├── Vision3DPanel.xaml / .cs  # 3D 深度图转点云、滤波、拟合、配准与表面匹配
│   │   ├── Controls/PointCloudView.cs # 软件渲染的可交互 3D 点云视图
│   │   ├── CloudPanel.xaml / .cs    # 多云对象存储 / 告警推送 / 云推理 + AWS IoT / Lambda
│   │   ├── IndustrialPanel.xaml / .cs   # Modbus / OPC UA / 条码枪 / 报工 / PLC 结果绑定入口
│   │   ├── ProductionLineCard.xaml / .cs # 产线统计卡片（计数 / 良率 / MES）
│   │   ├── FeasibilityPanel.xaml / .cs  # 质量可行性：请求表单 + 报告摘要/缺陷明细/证据
│   │   ├── MultiCameraPanel.xaml / .cs  # 多相机：注册表编辑 + 实时状态列表（启动/停止）
│   │   └── LogPanel.xaml / .cs      # 应用日志
│   ├── AI/                          # 主动感知、卡尔曼跟踪、数字孪生、缺陷判定
│   ├── Cloud/                       # 多云服务（不引入额外 NuGet 包）
│   │   ├── CloudStorageOptions.cs   # 提供商目录（AWS/OSS/COS/OBS/R2/B2/DO/Wasabi/GCS/MinIO/Azure）+ 工厂
│   │   ├── ICloudStorageService.cs  # 与提供商无关的存储接口
│   │   ├── S3Service.cs             # S3 兼容上传、列表、预签名 URL、健康检查
│   │   ├── AzureBlobStorageService.cs # Azure Blob 容器 SAS 上传/列表/健康检查
│   │   ├── CloudNotificationService.cs # 钉钉/企业微信/飞书/Slack/Teams/通用告警推送
│   │   ├── CloudVisionInferenceClient.cs # KServe v2 / Triton + 通用 JSON 视觉推理
│   │   ├── IoTService.cs            # AWS IoT Core X.509 mTLS 发布
│   │   └── LambdaClient.cs          # AWS Lambda 客户端
│   ├── Industrial/                  # 设备驱动 + 产线编排
│   │   ├── ModbusTcpDriver.cs       # Modbus TCP
│   │   ├── OpcUaDriver.cs           # OPC UA
│   │   ├── SerialScanDriver.cs      # 串口条码枪
│   │   ├── TcpScanDriver.cs         # TCP 条码枪
│   │   ├── StabilityFilter.cs       # 连续 N 帧稳定判定（刻意不做多数投票）
│   │   ├── ProductionLineService.cs # 检出 → 稳定 → 计数 → 上报 的编排层
│   │   ├── ModbusRegisterOrder.cs   # 16/32 位寄存器布局（ABCD/BADC/CDAB/DCBA）
│   │   ├── MesClient.cs             # MES 网关客户端（见上文协议）
│   │   └── Plc/                     # 协议无关的 PLC 配方/报警 + 检测结果绑定
│   │       ├── InspectionPlcBinding.cs # PASS/NG/RECHECK + 订单号/SN → PLC 点位（默认 M20.0–M20.3）
│   │       ├── PlcResultPublisher.cs   # 串行化写入、可选 DB3 字与回读
│   │       └── PlcResultBindingController.cs # 绑定对话框逻辑：点位表解析、发布 / 回读
│   ├── CameraBridge/                # Virtual-Path-Core CameraBridge 实时源适配器
│   │   ├── CameraBridgeClient.cs    # 内参、16 位深度 PNG、RGB JPEG、MJPEG 配对与重试/重连
│   │   ├── CameraBridgeHttpTransport.cs # Core 提前关闭 HTTP 连接的裸请求行回退传输
│   │   ├── CameraBridgeImageCodec.cs # 16 位深度 PNG → 毫米，JPEG/PNG → RGB ColorFrame
│   │   ├── MjpegMultipartReader.cs  # multipart/x-mixed-replace 解析器
│   │   └── CameraBridgeModels.cs, CameraBridgeOptions.cs, CameraFrame.cs
│   ├── Feasibility/                 # 契约 v1 质量可行性验证
│   │   ├── FeasibilityValidator.cs  # 合成 / 数据集 / 实时样本 → 报告 + 证据
│   │   ├── SyntheticFeasibilityGenerator.cs # 确定性毫米尺度缺陷样本生成
│   │   ├── FeasibilityModels.cs     # 请求/报告 DTO（feasibility-report.v1）
│   │   ├── FeasibilityRunService.cs # 运行 id + 有界报告存储，供 REST 使用
│   │   └── FeasibilityPanelController.cs # 质量可行性页面逻辑：表单 → 请求、运行/取消、保存报告
│   ├── MultiCamera/                 # 多相机注册表 + 并发会话管理器
│   │   ├── CameraRegistry.cs        # 线程安全注册表、状态/内参缓存、JSON 持久化
│   │   ├── MultiCameraManager.cs    # 每相机会话、帧路由、重启/故障隔离
│   │   └── MultiCameraPanelController.cs # 多相机页面逻辑：编辑校验、增改删、JSON 持久化、启动/停止
│   ├── Integration/                 # 对外/对内系统集成（不引入额外 NuGet 包）
│   │   ├── IntegrationHub.cs        # 扇出：结果缓存 + REST/OpenAPI/SSE + Webhook + MQTT + 审计
│   │   ├── LocalApiServer.cs        # 基于 TcpListener 的回环 REST/OpenAPI/SSE
│   │   ├── WebhookPublisher.cs      # 通用 JSON Webhook（可选 Bearer）
│   │   ├── MqttPublisher.cs         # 原生 MQTT 3.1.1 + Sparkplug B protobuf DDATA
│   │   ├── AuditLogWriter.cs        # 后台 JSON Lines 审计写入
│   │   ├── InspectionResultEvent.cs # 统一 Schema v1.0 事件
│   │   └── InspectionResultStore.cs # 结果环形缓冲 + SSE 实时订阅
│   ├── Components/                  # 采集 + 图像处理组件
│   │   ├── VideoStreamUrl.cs        # 视频流协议/URL 校验与拼接
│   │   ├── ImageSequenceReplay.cs   # 图片序列目录排序枚举
│   │   └── RecordingComponent.cs    # MP4/H.264 → mp4v/MJPG → AVI 回退录制
│   ├── Converters/                  # 值转换器（日志级别 → 颜色 等）
│   └── face_detection_yunet_2023mar.onnx
├── VirtualPathVision.Tests/         # 无界面回归测试（943 项断言，含 27 项 PLC 协议 + 48 项 PLC 结果绑定 + 37 项 Modbus TCP 回环 + 20 项真实 CameraBridge 实机 + 17 项浸泡/压测 + 58 项 UI 控制器 + 20 项 WPF 界面冒烟 + 11 项本地化一致性）
│   ├── ProductionLineTests.cs       # 稳定判定、目标跟踪、MES 协议与报文
│   ├── ShutdownDeadlockTests.cs     # 关窗死锁、Dispose 幂等
│   ├── InspectionTests.cs           # 检测召回/误报、边缘掩膜、代理升级与复检
│   ├── IntegrationTests.cs          # REST/OpenAPI/SSE、Webhook、MQTT + Sparkplug、审计
│   ├── InteropTests.cs              # 流 URL、图片序列、录像编码、Modbus32、OPC UA、AI 清单、PLY/PCD/OBJ/STL、标定 YAML
│   ├── CloudTests.cs                # 存储目录/Azure、告警签名与报文、KServe/通用推理
│   ├── CameraBridgeTests.cs         # 假 CameraBridge 服务器：内参、16 位深度 PNG、MJPEG、重试/重连/取消
│   ├── FeasibilityTests.cs          # 复制的契约 fixture、合成/数据集/实时运行、聚合数学、REST 接口
│   ├── PlcResultBindingTests.cs     # 内存 PLC 仿真器上 PASS/NG/RECHECK + 订单号/SN 写入与回读
│   ├── ModbusLoopbackTests.cs       # 真实 NModbus TCP 从站回环：ModbusTcpPlcClient 发布结果、配方/报警/结果绑定共存、ModbusTcpDriver
│   ├── MultiCameraTests.cs          # 注册表 CRUD/持久化 + 管理器路由/故障隔离/恢复（假相机服务器）
│   ├── LiveCameraBridgeTests.cs     # 真实 VirtualPathCore.CameraBridge --serve 进程：内参/深度/RGB/MJPEG、重连、实时可行性与 REST
│   ├── CameraBridgeLoadTests.cs     # 真实 Core 浸泡（VPV_SOAK_SECONDS）+ MultiCameraManager 对 4–8 路假相机压测（VPV_LOAD_*）
│   ├── UiControllersTests.cs        # 可行性 / PLC 绑定 / 多相机面板控制器（无界面）
│   ├── UiSmokeTests.cs              # STA WPF 冒烟：真实 App 资源/主题，面板 + PLC 对话框 + 主窗口离屏，中英文切换
│   ├── LocalizationParityTests.cs   # Strings.resx / Strings.en.resx：XML 解析、重复键、键集合一致、无空值/纯空白值
│   ├── FakeCameraBridgeServer.cs    # 进程内假 CameraBridge（TcpListener）+ 图像/等待辅助
│   └── contracts/                   # 复制的 feasibility-report.v1 schema 与示例（来源见 README）
├── VirtualPathVision.Inspection/    # 无界面检测器、代理闭环、数据集与评测
├── VirtualPathVision.Vision3D/      # 无框架依赖的 3D 视觉算法库（纯 C#）
│   ├── PointCloudIo.cs              # PLY（ASCII/二进制 LE/BE）+ PCD（ASCII/二进制）读写
│   ├── MeshIo.cs                    # OBJ/STL 读写
│   └── CameraCalibrationIo.cs       # OpenCV YAML + ROS camera_info 导出
├── docs/QUICKSTART.md               # 5 分钟无硬件快速上手（英文正文 + 简体中文速览）
├── docs/3D_VISION.md                # 3D 视觉说明：使用、算法、API 与测试
├── docs/FEASIBILITY.md              # CameraBridge 适配器、可行性 API/报告、PLC 结果绑定、多相机、WPF 面板、实机验证
├── scripts/verify-live-camerabridge.ps1 # 针对真实 Core CameraBridge 进程的独立实机冒烟脚本
├── scripts/verify-camerabridge-load.ps1 # 独立浸泡（默认 300 秒真实 Core）+ 8 路 720p 多相机压测脚本（环境变量/参数可调）
├── docs/INTEGRATION.md              # REST/OpenAPI/SSE、Webhook、MQTT/Sparkplug B、审计接口契约
├── docs/CLOUD.md                    # 多云存储、告警推送、云推理、AWS IoT/Lambda 说明
├── VirtualPathVision.Benchmark/   # 命令行：dataset / eval / agent / probe / aws / all
├── infra/                           # CloudFormation 模板 + AWS 部署验证说明
├── docs/                              # 技术报告、架构图、3D/PLC 指南、品牌资源
├── TestImages/                      # 合成测试图片（场景、模板、程序生成人脸）
└── docs/images/                     # README 使用的截图
```

### 核心架构

| 组件 | 职责 |
|------|------|
| `VideoCaptureComponent` | `LocalCamera`（可选设备序号）/ `NetworkStream`（完整 rtsp/http URL 或协议+主机+端口+路径）/ `FileReplay`（视频文件或排序图片目录）三种信号源；网络流自动降级尝试 API（ANY → DSHOW → MSMF）；录像回放支持节流与循环。原生句柄的释放被推迟到采集循环真正退出之后 |
| `ImageDisplayComponent` | 批量 `Dispatcher.Invoke` 双图更新 |
| `ImageProcessingComponent` | 5 种经典模式：Canny、Sobel、Laplacian、二值化、轮廓检测；彩色输入按通道合并边缘/梯度，等亮度的红/蓝目标仍保留边界 |
| `FaceDetectionComponent` | OpenCV 5 `FaceDetectorYN`（YuNet ONNX）——检测框 + 5 个关键点 + 置信度；模型缺失时优雅降级为"不可用" |
| `BarcodeDetectionComponent` | ZXing.Net 解码 QR/DataMatrix/EAN/UPC/Code128/Code39，帧节流 + 结果缓存（单调时钟计时） |
| `ColorDetectionComponent` | HSV `InRange` 掩码 + 形态学 + 轮廓，9 种预设色 + 点击取色（支持跨色环接缝）。可选输出每个目标的中心与包围盒——产线编排层需要位置来区分"同一件的连续帧"与"新的一件" |
| `TemplateMatchComponent` | `MatchTemplate`（CCoeffNormed）+ 阈值过滤 + 分数叠加，模板读写加锁 |
| `ShapeDetectionComponent` | 颜色感知 Canny + 闭合边缘环内的孔洞轮廓 + 凸包多边形逼近/圆形度/圆度；过滤文字小面积、细长装饰线与内部高密度边缘的二维码/条码区域；共用主界面的 Canny 阈值滑块 |
| `FeatureMatchComponent` | ORB 特征点 + BFMatcher 比率测试 + RANSAC 单应矩阵，绘制透视定位框 |
| `EnhancementComponent` | CLAHE 直方图均衡 + 非锐化掩模 |
| `RecordingComponent` | `VideoWriter` 录制：`.mp4` 依次尝试 `avc1` → `mp4v` → `MJPG`，容器/编码不可用时回退 AVI/MJPG |
| `ModbusTcpDriver` | Modbus TCP 主站：批量读取、FC16 多寄存器写入，以及 ABCD/BADC/CDAB/DCBA 字序的 U32/F32 辅助方法 |
| `OpcUaDriver` | OPC UA 客户端：可选用户名/密码身份、安全策略/模式、批量 `ReadNodesAsync` 与 `SubscribeAsync` 订阅 |
| `IntegrationHub` | 把每件稳定判定的工件扇出到内存结果缓存 + SSE 订阅、可选 Webhook、可选 MQTT/Sparkplug B 与 JSONL 审计 |
| `Cloud services` | 与提供商无关的对象存储（`S3Service` + `AzureBlobStorageService`）、告警推送（`CloudNotificationService`）与云视觉推理（`CloudVisionInferenceClient`），带健康检查、提供商预设与无界面测试；见 [docs/CLOUD.md](docs/CLOUD.md) |
| `ThresholdParameterComponent` | 范围/大小关系校验并触发 `OnThresholdsChanged` |
| `TranslationService` | `INotifyPropertyChanged` 单例，基于 `ResourceManager`，同时设置 `DefaultThreadCurrent*` 以覆盖后台线程 |
| `StabilityFilter` | 连续 N 帧同结论才判定；结论跳变即清零，超时作废。**刻意不做多数投票**——见上文 |
| `ProductionLineService` | 编排层：检出 → 稳定判定 → 计数 → 上报。目标跟踪用「签名 + 邻近距离」而非位置分桶（分桶在移动工件上不成立） |
| `MesClient` | MES 网关客户端；通过 `/api/auth/login` 登录并把 JWT 缓存在内存，401 时自动重登一次；按 DTO 截断字段，区分 4xx（不重试）与 5xx（指数退避）；上报不阻塞采集线程 |
| `CameraBridgeClient` | Core CameraBridge 实时源适配器：校验内参 JSON、16 位深度 PNG 转毫米、读取 RGB JPEG、把 MJPEG 帧与深度/内参配对；指数退避重试/重连并跟踪 Connected/Reconnecting/Error 与最后帧时间 |
| `FeasibilityValidator` + REST | 用 `DefectDetector` / `InspectionAgent` 评估确定性合成样本、数据集目录或实时 CameraBridge 样本，计算检出率/误报率、按缺陷类型统计与最小可检尺寸，写出证据与 `feasibility-report.json`，并通过 `POST/GET /api/v1/feasibility` 提供契约 v1 报告 |
| `PlcResultPublisher` + `InspectionPlcBinding` | 把 PASS/NG/RECHECK 写入可配置 PLC 位（默认 M20.0–M20.3，含就绪锁存位）并可附带 16/32 位订单号与 ASCII SN 字，写入后回读校验；串行化执行，可与配方握手共存 |
| `CameraRegistry` + `MultiCameraManager` | 线程安全相机注册表（端点 URL 或本地设备序号、启用标志、内参缓存、状态/FPS/最后帧/错误）与 JSON 持久化；为每个启用的相机运行受监督的 CameraBridge 会话，支持按相机帧回调、状态事件与自动重连 |
| `AppLogger` | 单例日志，INFO/WARN/ERROR 三级，上限 2000 条，自动封送到 UI 线程 |

> **线程约定**：采集在后台线程上跑，因此
> **实时路径上的 UI 更新一律非阻塞**——每帧刷新用 `InvokeUi`（带在途去重，
> 只保留最新帧），一次性事件用 `PostUi`（不去重，丢了就补不回来）。
> 阻塞式 `Dispatcher.Invoke` 会让采集线程等 UI 线程，而关窗时 UI 线程可能
> 正等采集线程——这正是本项目曾经永久卡死的原因。

---

## 国际化

- 默认语言为**英文**（点击标题栏 **EN/中** 切换到中文）
- 所有面向用户的 UI 文案由 `.resx` 资源文件管理
- 新增语言：复制 `Strings.en.resx`，重命名为 `Strings.xx.resx` 并翻译即可

> **说明：** 各驱动/组件输出的诊断日志目前仍为中文，仅出现在**日志**面板，尚未国际化。

---

## 环境要求

- .NET 8 SDK（仅编译需要；下方发布包已自包含运行时）
- Windows 10/11（WPF）
- NuGet 包（自动还原）：
  - `OpenCvSharp5` – OpenCV 5 绑定
  - `OpenCvSharp5.runtime.win` – OpenCV 原生库
  - `OpenCvSharp5.WpfExtensions` – `BitmapSource` 转换
  - `ZXing.Net` – 二维码/条码解码
  - `AWSSDK.S3` / `AWSSDK.Lambda` / `AWSSDK.SimpleNotificationService` – AWS 集成
  - `NModbus` / `OPCFoundation.NetStandard.Opc.Ua.*` – 工业协议
  - `Microsoft.Data.Sqlite` – 本地报工数据存储

### 配置说明

`VirtualPathVision/appsettings.json` 只在**启动时读取一次**，修改后需重启程序才会生效。
界面偏好（语言、主题、侧栏展开状态）保存在可执行文件同目录的 `user_settings.json`。

| 配置段 | 内容 |
|--------|------|
| `Industrial` | Modbus TCP、OPC UA、串口条码枪、TCP 条码枪、报工数据库 |
| `AI` | YOLO 模型路径、置信度 / NMS 阈值、输入尺寸、最大丢失帧数、DNN 后端/目标设备 |
| `AWS` | 区域、S3 桶、IoT 端点与证书路径、Topic 前缀、Lambda 函数 |
| `Integration` | 设备 ID、本地 API（启用/端口/Token）、Webhook（URL/Token）、MQTT/Sparkplug B Broker 与主题、审计日志路径 |
| `Cloud` | 存储提供商/Endpoint/桶/区域/密钥/前缀、告警推送提供商/Webhook/加签密钥/Token、推理协议/Endpoint/模型/输入尺寸/标签/Token |

---

## 快速开始

> **想先快速体验？** 请阅读 [5 分钟无硬件快速上手](docs/QUICKSTART.md) —— 无需相机、PLC、云凭据或 Virtual-Path-Core，即可依次体验图像处理、3D 视觉、PLC 内存仿真器、质量可行性与多相机页面（英文正文，文末附简体中文速览）。

### 直接下载（无需编译）

从 [Releases](../../releases/latest) 下载最新的自包含包：

1. 下载 `VirtualPathVision-win-x64-vX.Y.Z.zip`
2. 解压到任意目录
3. 运行 `VirtualPathVision.exe`

> **版本说明：** `v3.4.0` 新增 MES 登录与工单绑定、标准集成接口（本机 REST/SSE、Webhook、MQTT/Sparkplug B DDATA）、多云存储/告警推送/云端推理、相机/录像/协议/3D 互操作增强、界面细节优化以及图像处理精度审计（基准召回率 86.00 %、F1 92.47 %、代理一致率 92.88 %）；感谢 [@rajvveer](https://github.com/rajvveer) 提交的 [PR #9](https://github.com/Virtual-Path/virtual-path-vision/pull/9)。`v3.3.0` 已新增 3D 视觉工作台与 PLC 配方/报警层。

### 从源码构建

```bash
# 克隆仓库
git clone https://github.com/virtual-path/virtual-path-vision.git
cd virtual-path-vision

# 还原并编译
dotnet restore
dotnet build -c Release

# 运行
dotnet run --project VirtualPathVision/VirtualPathVision.csproj
```

或用 Visual Studio 2022 打开 `VirtualPathVision.sln`，按 **F5** 运行。

### 使用内置测试图片

在"加载图片"对话框中选择 `TestImages/` 目录下的图片：

| 图片 | 测试内容 |
|------|----------|
| `test_scene.png` | 全部处理模式——边缘、轮廓、形状、颜色、QR（内容为 `https://github.com/virtual-path/virtual-path-vision`）与条码（内容为 `OPENCV5`） |
| `template_green.png` | 模板匹配（绿色方块，匹配度 ≈ 1.0） |
| `template_qr.png` | 特征点匹配（纹理丰富的 QR 裁剪图） |
| `face_sample.png` | 人脸检测（程序生成的合成插画人脸） |

---

## 技术栈

| 技术            | 说明                           |
|-----------------|--------------------------------|
| `WPF`           | Windows 桌面 UI 框架           |
| `OpenCvSharp5`  | OpenCV 5 的 .NET 封装          |
| `AWS SDK v4`    | S3 兼容存储 / Lambda / SNS / IoT 集成 |
| `ZXing.Net`     | 二维码与条码解码               |
| `C#`            | 主要编程语言                   |
| `XAML`          | 界面设计与布局                 |
| `.resx`         | 国际化资源文件                 |

---

## 路线图

v3.5 → v4.0 的计划见置顶[路线图](https://github.com/Virtual-Path/virtual-path-vision/issues/8)。
适合首次贡献的入口：[`good first issues`](https://github.com/Virtual-Path/virtual-path-vision/labels/good%20first%20issue)
与 [`help wanted`](https://github.com/Virtual-Path/virtual-path-vision/labels/help%20wanted)。

---

## 贡献

欢迎参与贡献！请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 与[行为准则](CODE_OF_CONDUCT.md)。
问题与想法欢迎到 [Discussions](https://github.com/Virtual-Path/virtual-path-vision/discussions) 交流。
安全问题请按 [SECURITY.md](SECURITY.md) 私密上报。

---

## 许可证

基于 [GNU 通用公共许可证 v3.0](LICENSE) 发布。
第三方依赖、内置 YuNet 模型与字体许可证详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

© 2026 xianshi3 及贡献者。
