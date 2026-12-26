# 5-Minute No-Hardware Quickstart

See the headline features of Virtual Path Vision in under five minutes — with **no physical camera, no PLC, no cloud/AWS account and no Virtual-Path-Core checkout**.

Every step runs locally on the synthetic assets and in-memory simulators bundled with the app. The only requirement is Windows 10/11 x64.

> The labels below are the English UI strings. You can switch language in **Settings** (gear icon at the bottom of the sidebar).

---

## 0. Start the app

**From a release (no build):**

1. Download the latest `VirtualPathVision-win-x64-vX.Y.Z.zip` from [Releases](https://github.com/Virtual-Path/virtual-path-vision/releases/latest) and extract it to any folder.
2. Run `VirtualPathVision.exe`.

**From source (needs the .NET 8 SDK):**

```powershell
dotnet run --project VirtualPathVision
```

**Expected:** the main window opens on the **Camera** page with the sidebar on the left (`Workspace`: **Camera**, **Image Processing**, **AI Detection**, **3D**, **Feasibility**, **Cameras**; `System & Integrations`: **Cloud**, **Industrial**, **Log**). The preview shows **No Signal** — that is expected, because the tour never opens a real camera.

---

## 1. Classic image processing (Camera + Image Processing)

1. Stay on the **Camera** page and click **Dual View** (top right, next to **Load Image**). It becomes highlighted.
   **Expected:** the preview splits into two empty panes.
2. Click **Load Image**, browse to `TestImages/test_scene.png` (in the extracted release folder, or in the repository's `TestImages` folder when running from source) and open it.
   **Expected:** the left pane shows the synthetic *Virtual Path Vision Test Scene* (red circle, green square, blue triangle, hexagon, star, cyan ellipse, white ring, QR code + barcode). The right pane shows Canny edges, because **Canny Edge** is the default mode. The status bar at the bottom shows `test_scene.png`.
3. In the sidebar, open **Image Processing**.
   **Expected:** the page shows **Image Processing**, a **Canny Edge** badge, the **Mode:** dropdown set to **Canny Edge**, a **Thresholds** card (**Threshold 1** = 100, **Threshold 2** = 200, **Apply**) and a **Processing Result** card (Faces 0, Objects 0, Threshold: 100 ~ 200).
4. Open the **Mode:** dropdown.
   **Expected:** 12 modes are listed: `Canny Edge`, `Sobel Gradient`, `Laplacian`, `Binary Threshold`, `Contour Detection`, `QR / Barcode`, `Color Detection`, `Template Match`, `Shape Detection`, `Feature Matching`, `Enhancement`, `Surface Defect`.
5. Select **Contour Detection**, click **Camera** in the sidebar, then click **Load Image** again and reopen `TestImages/test_scene.png`.
   **Expected:** the right pane now shows green contour outlines, and **Image Processing → Processing Result** shows **Objects 27** with `Threshold: 100 ~ 200`.
   > The static image is processed when it is loaded, so after changing the mode or thresholds, reload the image from the **Camera** page. If you edit a threshold value, click **Apply** before reloading.
6. Try **Shape Detection** the same way (select it in **Mode:**, go back to **Camera**, click **Load Image**, reopen `test_scene.png`).
   **Expected:** the right pane outlines and labels the shapes (`Circle`, `Rect`, `Triangle`, `Polygon`), and **Processing Result** shows **Objects 8** with `Rectx2 Circlex2 Trianglex1 Polygonx3`.
   - Optional: **Color Detection** keeps only the selected colour (default `Red`) and draws a green box around it; **Processing Result** shows **Objects 1**.
   - Note on **QR / Barcode**: the decoder runs every 6th call, which is ideal for the live camera. On a still image the first few loads show no reading; with a fresh session the barcode is drawn on the right pane and **Processing Result** shows `OPENCV5` on the 6th load.

**What you just saw:** offline analysis of a bundled test image with OpenCV 5 — no camera or Core process involved.

---

## 2. 3D vision on a synthetic demo scene

1. In the sidebar, open **3D**.
   **Expected:** the **3D Vision** page shows an empty point-cloud viewer with the summary **No point cloud** and an **Output** log below it.
2. Click **Demo scene** (top right of the viewer).
   **Expected:** a coloured point cloud appears (floor plane + three objects), the summary shows `Points 27,648  Size 409.896 × 309.237 × 75.702 mm`, and **Output** logs `Depth 192×144 → 27,648 points (fx=300, fy=300, scale=1)` followed by `Demo depth scene generated (floor plane + three objects). Try ROI, clustering, plane fitting, triangulation and surface matching next.` The **Colour mode** dropdown is set to **Height**.
3. Drag inside the viewer with the left mouse button to rotate, and use the mouse wheel to zoom. (The hint in the bottom-left corner lists the controls: left drag rotate, wheel zoom, right drag pan, double click reset.)
   **Expected:** the point cloud rotates and zooms smoothly.
4. In the right-hand column, under **Filtering, downsampling & connected components**, click **Voxel downsample** (Voxel size 4).
   **Expected:** the summary drops to `Points 9,139  Size 408.927 × 308.898 × 75.692 mm`, and **Output** adds `Voxel downsample (size 4): 27,648 -> 9,139 points.`
5. Under **Plane fitting**, click **Fit plane (RANSAC)**.
   **Expected:** the dominant floor plane is fitted and **Output** adds a line like `Plane fit: normal (-0.042, -0.032, 0.999), d=639.207, inliers 7,726/9,139 (84.6%), RMSE=0.258`. Click **Distance statistics and plane pose** to append the plane-distance and plane-pose lines (`Plane-to-plane distance: ...`, `Plane frame origin=...`). Values can vary slightly between runs.

**What you just saw:** depth-to-point-cloud, filtering and RANSAC plane fitting on generated data — no depth camera, Core service or GPU required.

---

## 3. PLC recipe & alarms with the in-memory simulator

1. In the sidebar, open **Industrial**. Scroll down to the **PLC Recipe & Alarm** card (above it are the **Production Line**, **Modbus TCP**, **OPC-UA**, **Barcode Scanner** and **Work Report** cards, which stay disconnected/empty and are not needed here).
   **Expected:** **Protocol** is already set to **In-memory Simulator**; the status dot is grey and the card shows **Disconnected**.
2. Leave **Protocol** at **In-memory Simulator** and click **Connect**.
   **Expected:** the header status changes to **Connected**, and the result panel shows `Connected: In-memory Simulator` and `Alarms: --`. The heartbeat line toggles about once per second (`Heartbeat: ON` / `Heartbeat: OFF`). **Download Recipe**, **Read Back**, **Read Alarms**, **Heartbeat Tick** and **Seed Test Alarm** become enabled; **Connect** is disabled and **Disconnect** is enabled.
3. Leave the defaults (**Recipe ID** 1, **Version** 1, **Parameters (14 words)** `100,101,102,103,104,105,106,107,108,109,110,111,112,113`) and click **Download Recipe**.
   **Expected:** the result panel shows `Ok: Recipe downloaded and verified. (attempts=1)`.
4. Click **Read Back**.
   **Expected:** the result panel shows `Readback: ID=1 Version=1 Params=100,101,102,103,104,105,106,107,108,109,110,111,112,113`.
5. Click **Seed Test Alarm**.
   **Expected:** the result panel shows `Seeded DB2 alarm words and read them back.` and the alarm line shows `Alarms: 2 [A1(W0.B1), A35(W2.B3)]`.
6. Click **Read Alarms**.
   **Expected:** the alarm line reads `Alarms: 2 [A1(W0.B1), A35(W2.B3)]` again (the two seeded bits are parsed from DB2).

**What you just saw:** a complete recipe download/read-back handshake and alarm read against an in-memory PLC simulator — no S7/Modbus hardware, Snap7 or PLC network needed.

---

## 4. Quality feasibility report (synthetic samples)

1. In the sidebar, open **Feasibility**.
   **Expected:** the **Quality Feasibility** page shows a **Validation Request** card on the left and a **Result** card with the badge **NO RUN YET** on the right. The defaults are **Sample source** = `Synthetic samples (built-in generator)`, **Defect types** = `scratch, spot, stain`, **Min defect size (mm)** = `0.4`, **Max defect size (mm)** = `2.0`, **Sample / frame count** = `30`, **Random seed** = `42`, **Min detection rate (0–1)** = `0.9`, **Max false-positive rate (0–1)** = `0.05`.
2. Click **Run validation** (keep the defaults).
   **Expected:** the status briefly shows `Running feasibility validation…`, then within a few seconds (about 2 s on a typical desktop) `Completed: 30 · Detection rate 100% · False-positive rate 0%`.
   The badge turns green **FEASIBLE**, and the **Result** card lists **Samples evaluated** 30, **Detection rate** 100%, **False-positive rate** 0%, **Min detectable size** 0.4 mm, **Algorithm profile** `surface-defect-v1+agentic-recheck`, **Camera resolution** 640×480 and a **Generated at (UTC)** timestamp.
   The **Defect type breakdown** shows `scratch` 8/8, `spot` 7/7 and `stain` 7/7 (all 100%), **Notes** is filled in, and **Evidence** lists 30 PNGs (`0001-scratch.png` … `0030-good.png`), each with an **Open** button. **Save report JSON** becomes enabled.
3. Optional: click an **Open** button to view an evidence PNG, or **Save report JSON** to save the contract-v1 report. Evidence PNGs and `feasibility-report.json` are also written under `artifacts\feasibility\run-…\` relative to the app's working folder.

**What you just saw:** a deterministic synthetic feasibility study with detection/false-positive rates, per-defect-type breakdown and evidence files — no dataset, camera or cloud service needed.

---

## 5. Optional: Cameras page

In the sidebar, open **Cameras**.

**Expected:** the **Multi-Camera** page shows the **Registry file** path, a **Registered cameras** list with **Start all**, **Stop all**, **Reload** and **Save registry**, and a **Camera editor** (`ID`, `Name`, `Station`, `Line`, `Endpoint URL (CameraBridge)`, `Local device index (alternative)`, `Enabled`, **Save camera**, **New**, **Remove**). On a fresh profile the list is empty and shows `No cameras registered yet. Fill in the editor and click “Save camera”.`; an existing registry may list a camera as `Offline`.

This page is a registry/editor for CameraBridge endpoints — live streams here need Virtual-Path-Core or another CameraBridge server, so nothing needs to be started for this tour.

---

## 6. Optional for developers: run the headless test suite

```powershell
dotnet run --project VirtualPathVision.Tests
```

**Expected:** each suite prints `PASS` lines and a summary; the run finishes with **943 PASS / 0 FAIL** (about two minutes on a typical developer machine) and exits with code 0. The last suite is the localization parity check (`=== localization parity tests: 11 passed, 0 failed ===`). No camera, PLC, cloud credentials or Core checkout are required; live Core checks report skip-style passes when the sibling repository is unavailable.

To run just the localization check:

```powershell
dotnet run --project VirtualPathVision.Tests -- --only localization
```

---

## Notes & troubleshooting

- **Image Processing page has no preview.** The preview lives on the **Camera** page; enable **Dual View** to see original (left) and processed result (right). Static images are processed at load time, so reload after changing the mode or clicking **Apply** for thresholds.
- **QR / Barcode on a still image:** the decoder runs every 6th call; reload the image a few times to see the decoded text. Live camera streams decode continuously.
- **This tour does not validate real hardware or services.** It does not use a physical camera, a real PLC/S7/Modbus/OPC UA device, live AWS/cloud accounts, MES, or Virtual-Path-Core. Those paths are covered separately in [`3D_VISION.md`](3D_VISION.md), [`PLC_PROTOCOL.md`](PLC_PROTOCOL.md), [`FEASIBILITY.md`](FEASIBILITY.md) and [`CLOUD.md`](CLOUD.md).
- **Release zip vs. source build:** both show the same UI; the labels above were checked against the current desktop app in English. If your app is in 中文, switch language under **Settings** or use the Chinese summary below.

---

## 简体中文速览

无需真实相机、PLC、云账号或 Virtual-Path-Core，约 5 分钟即可在本地体验全部核心功能（仅需 Windows 10/11 x64）：

1. **启动**：解压 `VirtualPathVision-win-x64-vX.Y.Z.zip` 后运行 `VirtualPathVision.exe`；或从源码运行 `dotnet run --project VirtualPathVision`。默认打开 **摄像头** 页，预览显示"无信号"属正常。
2. **图像处理**：在 **摄像头** 页点右上角 **双视图**，再点 **加载图片** 选择 `TestImages/test_scene.png`——左窗为原图，右窗为 Canny 边缘。到 **图像处理** 页把 **模式** 换成 **轮廓检测**，回到 **摄像头** 重新 **加载图片**：右窗显示绿色轮廓，**处理结果** 中 **目标** 为 27；换成 **形状识别** 后显示 8 个形状及分类统计（`Rectx2 Circlex2 Trianglex1 Polygonx3`）。注意：静态图在加载时处理，改模式或阈值（改完先点 **应用**）后需重新加载；**QR/条码识别** 每 6 帧才解码一次，静态图需多加载几次，第 6 次才会显示 `OPENCV5`。
3. **3D**：进入 **3D** 页点 **示例场景**，生成合成点云（27,648 个点）；左键拖动旋转、滚轮缩放。点 **体素降采样**（9,139 个点）和 **RANSAC 拟合平面**，底部 **输出** 区会显示内点数与 RMSE 等统计。
4. **工业互联**：打开 **工业互联**，滚到 **PLC 配方与报警** 卡片，**协议** 保持 **内存仿真器**，点 **连接** → **下发配方**（`Ok: Recipe downloaded and verified.`）→ **回读**（`Readback: ID=1 Version=1 Params=100,…,113`）→ **写入测试报警** → **读取报警**（`Alarms: 2 [A1(W0.B1), A35(W2.B3)]`）。
5. **可行性**：打开 **可行性**，**样本来源** 保持 **合成样本（内置生成器）**，默认 **样本 / 帧数量** 为 30、**随机种子** 42；点 **运行验证**，数秒后徽章变为 **可行 FEASIBLE**，显示 30 个样本、检出率 100%、误报率 0%、**缺陷类型明细**（划痕/斑点/污渍）和 30 张 **证据文件** PNG（可点 **打开**），并生成 `artifacts\feasibility\run-…\feasibility-report.json`。
6. **多相机（可选）**：打开 **多相机** 可查看相机注册表与编辑器；实时 CameraBridge 流需要 Virtual-Path-Core，本 tour 无需启动。
7. **开发者（可选）**：`dotnet run --project VirtualPathVision.Tests` 运行无界面回归测试，预期 **943 PASS / 0 FAIL**（约 2 分钟）。

> 本速览不涉及真实相机、真实 PLC/S7/Modbus/OPC UA 设备、线上 AWS/云服务、MES 或 Virtual-Path-Core 的硬件验证；这些内容分别见 [`3D_VISION.md`](3D_VISION.md)、[`PLC_PROTOCOL.md`](PLC_PROTOCOL.md)、[`FEASIBILITY.md`](FEASIBILITY.md) 与 [`CLOUD.md`](CLOUD.md)。
