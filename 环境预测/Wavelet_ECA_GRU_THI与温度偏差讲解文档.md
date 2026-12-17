# Wavelet–ECA–GRU 模型原理与代码详解（面向 THI 与温度偏差预测）

> **对应源码**：
> - 温度偏差（TD）主模型：`温度偏差预测/gru+小波+eca/gru.py`、`grumodel.py`
> - 温湿指数（THI）主模型：`THI/gru.py`、`grumodel.py`
> - 双指标滚动预测与预警：`warning_simulation_v2.py`、`eval_warning_v2.py`
> - 相关性筛选与在线延时测试：`THI/correlation_analysis.py`、`预警测试/testTime.py`
>
> **对应论文**：Sai Luo et al., *Monitoring and Early Warning of the Cage-Rearing Broiler Farming Environment Based on an Inspection Robot*, **Animals** 2026, 16(9), 1417 (`animals-16-01417-v2.pdf`).

---

## 1. 业务背景：为什么同时预测温度偏差（TD）与温湿指数（THI）？

在规模化笼养肉鸡舍中，舍内热环境同时受到通风调控、采暖/湿帘降温、室外气象波动以及鸡群日龄代谢产热的耦合影响，呈现明显的**非平稳性**、**热惯性滞后**和**多尺度波动**特征。单一环境指标难以同时刻画“环控是否跑偏”与“鸡群热负荷有多高”，因此本系统分别对两个互补指标进行 **未来 30 分钟（6 个时间步）** 的超前预测：

1. **温度偏差（TD, Temperature Deviation）**——刻画**环境调控偏差**
   $$TD_t = T_{\text{in},t} - T_{\text{target},t}$$
   其中 $T_{\text{in},t}$ 为舍内实测温度（℃），$T_{\text{target},t}$ 为当前日龄对应的环控目标温度（℃）。TD 持续升高提示通风不足或降温失效（偏热风险），持续降低提示采暖不足或过通风（偏冷风险）。

2. **温湿指数（THI, Temperature–Humidity Index）**——刻画**温湿耦合热负荷**
   $$THI_t = (1.8 T_t + 32) - (0.55 - 0.0055 \cdot RH_t)(1.8 T_t - 26)$$
   其中 $T_t$ 为干球温度（℃），$RH_t$ 为舍内相对湿度（%）。即使温度偏差尚在允许范围内，高温高湿叠加仍可能引发热应激，THI 直接反映肉鸡综合热舒适与热应激等级。

两者共享同一套 **Wavelet–ECA–GRU** 深度时序架构，但依据 Pearson 相关性分析各自筛选输入特征并独立训练，最终在 `warning_simulation_v2.py` 中汇总输出双指标预警。

---

## 2. 端到端数据流与模型总体架构

整个预测与预警流水线按“多源采集（5 分钟聚合）→ 相关性特征筛选 → 因果滑动窗口小波分解 → 训练集拟合归一化 → 滑窗序列化 → ECA 通道加权 → GRU 时序编码 → 线性回归预测 → 双指标阈值判级”依次执行。

```mermaid
flowchart LR
    A["5min 聚合时序数据<br/>data/温湿度数据.csv (8458行)"] --> B["Pearson 特征筛选<br/>TD: 5特征 / THI: 4特征"]
    B --> C["按时间 8:2 划分<br/>避免未来信息泄漏"]
    C --> D["滑动窗口 db4 3层小波分解<br/>仅分解目标列并替换原目标列"]
    D --> E["训练集拟合 MinMaxScaler<br/>统一缩放特征与目标至 [0,1]"]
    E --> F["滑窗构造时序样本<br/>L=36(180min) 预测 H=6(30min)"]
    F --> G["ECALayer 通道注意力<br/>TD: C=8, k=3 / THI: C=7, k=1"]
    G --> H["单层 GRU 隐藏层<br/>hidden=128 + Dropout"]
    H --> I["取末时刻 h_t + Linear(128,1)<br/>反归一化输出未来30min预测值"]
    I --> J["双指标预警判断<br/>TD 偏热/偏冷 + THI 四级风险"]
```

### 张量维度逐层演化（Batch Size 记为 $B$）

| 处理阶段 | 温度偏差（TD）模型形状 | 温湿指数（THI）模型形状 | 代码位置 |
|---|---|---|---|
| 原始筛选特征表 | $(N, 5)$：`日龄, TD, 外界温度, CO2, 目标温度` | $(N, 4)$：`日龄, THI, 当前温度, 目标温度` | `gru.py` 特征配置 |
| 滑动窗口小波分解后 | $(N, 8)$：4 个小波分量替代 `温度偏差` + 4 个原始特征 | $(N, 7)$：4 个小波分量替代 `THI` + 3 个原始特征 | `wavelet_decompose_sliding()` |
| 构造三维时序输入 $X$ | $(B, 36, 8)$ | $(B, 36, 7)$ | `create_sequences()` |
| ECA `permute(0, 2, 1)` | $(B, 8, 36)$ | $(B, 7, 36)$ | `ECALayer.forward()` |
| ECA 全局平均池化 `avg_pool` | $(B, 8, 1)$ | $(B, 7, 1)$ | `nn.AdaptiveAvgPool1d(1)` |
| ECA 1D 卷积 + Sigmoid | $(B, 8, 1)$（卷积核 $k=3$） | $(B, 7, 1)$（卷积核 $k=1$） | `self.conv` + `self.sigmoid` |
| ECA 通道加权并还原维度 | $(B, 36, 8)$ | $(B, 36, 7)$ | `x_permuted * y.expand_as(...)` |
| GRU 编码 + Dropout | $(B, 36, 128)$ | $(B, 36, 128)$ | `self.gru_layers_list[0]` |
| 截取末时间步 `out[:, -1, :]` | $(B, 128)$ | $(B, 128)$ | `GRUWaveletModel.forward()` |
| 全连接回归输出 `self.fc` | $(B, 1)$（归一化空间） | $(B, 1)$（归一化空间） | `nn.Linear(128, 1)` |
| 反归一化最终预测 $\hat{y}_{t+6}$ | 标量（℃） | 标量（无量纲） | `target_scaler.inverse_transform()` |

---

## 3. 特征筛选与无泄漏数据预处理

### 3.1 Pearson 相关性特征筛选（`THI/correlation_analysis.py`）

利用全量 8,458 条记录计算各候选环境因子与 TD、THI 的 Pearson 相关系数 $r$，以 $|r| \ge 0.50$（中等及以上线性相关）为阈值筛选模型输入：

| 预测目标 | 筛选保留的协变量及 $|r|$（降序） | 最终原始输入特征（含目标历史值） | 原始维度 |
|---|---|---|---|
| **温度偏差（TD）** | `目标温度` ($-0.817$)、`日龄` ($+0.793$)、`CO2` ($-0.700$)、`外界温度` ($+0.584$) | `['日龄', '温度偏差', '外界温度', 'CO2', '目标温度']` | 5 |
| **温湿指数（THI）** | `当前温度` ($+0.921$)、`日龄` ($-0.754$)、`目标温度` ($+0.743$) | `['日龄', 'THI', '当前温度', '目标温度']` | 4 |

> **物理含义解释**：
> - TD 反映的是“实际温度相对设定温度的偏离”，因此受设定值 `目标温度`、鸡群产热/生长阶段 `日龄`、表征通风换气强度的 `CO2` 浓度以及室外热负荷 `外界温度` 主导；
> - THI 由舍内温度和湿度耦合决定，其中在夏季实测区间内 `当前温度` 的方差主导了 THI 变化（$r=0.921$），且随 `日龄` 增长目标温度阶梯下调，故 `日龄` 与 `目标温度` 呈强相关。

### 3.2 缺失值处理与按时间划分

原始数据中仅 `CO2` 存在 191 个缺失值（占比 2.26%）。代码中将变量分为两类分别填补：
- **连续变量**（TD 侧：`温度偏差, CO2, 目标温度, 外界温度`；THI 侧：`THI, 当前温度, 目标温度`）：`interpolate(method='linear', limit_direction='both')` 线性插值 + `ffill()` + `bfill()` 兜底；
- **离散变量**（`日龄`）：仅用 `ffill()` + `bfill()` 前后填充，避免产生小数日龄。

随后严格按时间先后顺序以 **8:2** 切分训练集（前 6,766 条）与测试集（后 1,692 条），**禁止随机打乱**，确保测试段完全位于训练段之后。

### 3.3 归一化与滑窗样本对齐

两个脚本均创建独立的 `feature_scaler = MinMaxScaler()` 与 `target_scaler = MinMaxScaler()`，且**仅在训练集上调用 `.fit()`**，将特征和目标映射到 $[0, 1]$：

$$z = \frac{x - x_{\min,\text{train}}}{x_{\max,\text{train}} - x_{\min,\text{train}}}$$

监督学习样本由滑窗构造，输入窗口长度 $L = \text{time\_step} = 36$（36 × 5 min = 180 min = 3 小时），预测步长 $H = \text{pred\_offset} = 6$（6 × 5 min = 30 min）：

- 第 $i$ 个输入序列覆盖索引区间 $[i,\; i + 35]$（共 36 步，末时刻记为 $t = i + 35$）；
- 对应的预测标签索引为 `i + time_step + pred_offset - 1 = i + 41`，即 $t + 6$ 时刻（30 分钟后）的真实值。

```python
# THI/gru.py 第 293–322 行（TD/gru.py 第 376–399 行逻辑完全等价）
def create_sequences(data, time_step, pred_offset):
    sequences = []
    for i in range(len(data) - time_step - pred_offset + 1):
        sequences.append(data.iloc[i:i + time_step].values)
    return np.array(sequences)

def create_targets(target_array, time_step, pred_offset):
    return target_array[time_step + pred_offset - 1:]
```

---

## 4. 核心模块一：无数据泄漏的滑动窗口小波变换（Sliding-Window DWT）

### 4.1 为什么要引入小波分解，且不能直接对整条序列分解？

鸡舍 TD 与 THI 序列同时叠加了：
- **低频慢变趋势**：随日龄降温曲线、昼夜气温周期演化的主趋势；
- **中高频局部波动**：风机启停、湿帘间歇喷淋、巡检扰动与传感噪声引发的瞬时抖动。

直接把混合序列送入 GRU，循环网络容易被高频毛刺干扰而产生峰谷滞后或幅值压缩。采用离散小波变换（DWT）可将单一目标序列拆解为不同频带的近似分量与细节分量，显式降低 GRU 建模难度。

但**传统整段小波分解（对整列做一次 `pywt.wavedec` 再 `upcoef` 重构）存在严重的未来信息泄漏**：小波滤波器的对称卷积窗会同时读取 $t$ 时刻之后的数据，导致线下测试虚高、线上无法部署。

### 4.2 代码实现：逐点因果滑窗 + 仅分解目标列

在 `温度偏差预测/gru+小波+eca/gru.py`（第 175–241 行）与 `THI/gru.py`（第 185–247 行）中，`wavelet_decompose_sliding` 通过以下四个设计彻底杜绝泄漏：

1. **先划分、后分解**：训练集与测试集在 8:2 划分后**分别独立调用** `wavelet_decompose_sliding`，测试集不会接触训练集边界之外的任何信息。
2. **因果历史窗口**：对任意时刻 $i$，仅截取截至当前时刻的历史片段 $S_i = [y_{\max(0, i-W+1)},\dots,y_i]$（默认 `window_size = time_step = 36`，在线延时验证脚本 `预警测试/testTime.py` 为 $W=56$）。当序列开端不足窗口长度 $W$ 时，采用 `np.pad(window_signal, (pad_width, 0), mode='edge')` **仅在左侧复制边界值补齐**。
3. **仅取末位系数对齐当前时刻**：对窗口信号调用 `coeffs = pywt.wavedec(window_signal, 'db4', level=3)`，每个子带**只取最后一个系数 `[-1]`** 作为当前时刻 $i$ 的多尺度表征：
   $$F^{\text{wav}}_i = \big[\, cA_3[-1],\; cD_3[-1],\; cD_2[-1],\; cD_1[-1] \,\big]$$
4. **仅分解目标列并替换原目标列**：其他协变量（如日龄、外界温度、CO₂、目标温度等）保持原样，原始目标列被 4 个小波分量替代，因此：
   - **TD 特征由 5 维扩展为 8 维**：`['日龄', '温度偏差_approx', '温度偏差_detail1', '温度偏差_detail2', '温度偏差_detail3', '外界温度', 'CO2', '目标温度']`
   - **THI 特征由 4 维扩展为 7 维**：`['日龄', 'THI_approx', 'THI_detail1', 'THI_detail2', 'THI_detail3', '当前温度', '目标温度']`

> **代码细节提醒（`pywt.wavedec` 返回顺序）**：
> `pywt.wavedec(x, 'db4', level=3)` 返回列表顺序为 `[cA3, cD3, cD2, cD1]`（由粗尺度到细尺度）。代码循环 `for j, detail in enumerate(coeffs[1:]):` 将其依次命名为 `detail1`、`detail2`、`detail3`：
> - `*_approx` $\leftrightarrow cA_3$（3 层近似系数，低频主趋势）
> - `*_detail1` $\leftrightarrow cD_3$（第 3 层细节系数，中低频波动）
> - `*_detail2` $\leftrightarrow cD_2$（第 2 层细节系数，中高频波动）
> - `*_detail3` $\leftrightarrow cD_1$（第 1 层细节系数，最高频瞬时抖动）
>
> 训练与推理阶段完全一致地按此列顺序组织特征，因此不影响模型精度；但在论文图表标注或答辩讲解时应注意代码中 `detail1/2/3` 对应尺度由粗到细（$D_3 \to D_2 \to D_1$）。

### 4.3 为什么选用 `db4` 小波基？

Daubechies 4（`db4`）具有 4 阶消失矩与 8 点紧支集滤波器，兼顾光滑趋势逼近能力与局部突变定位精度。论文 Table 10 对比了 `db2`、`db4`、`sym4` 三种小波基（其余超参数完全一致）：

| 预测目标 | `db2` (MAE / RMSE / R²) | **`db4` (MAE / RMSE / R²)** | `sym4` (MAE / RMSE / R²) |
|---|---|---|---|
| **TD** | 0.2399 / 0.3173 / 0.9073 | **0.2077 / 0.2886 / 0.9238** | 0.2226 / 0.3057 / 0.9139 |
| **THI** | 0.3681 / 0.4730 / 0.9118 | **0.3326 / 0.4309 / 0.9287** | 0.3636 / 0.4638 / 0.9152 |

`db4` 在两个任务的所有指标上均为最优，因此作为默认小波基写入模型检查点。

---

## 5. 核心模块二：高效通道注意力机制（ECA-Net）

### 5.1 设计动机：无降维的轻量级通道重标定

小波分解将目标列展开为 4 个频带分量后，再与协变量拼接，输入通道达到 7~8 维。不同通道在“平稳期”与“突变期”的贡献差异显著（例如低频 `approx` 决定基线，高频 `detail` 捕捉突发波动，协变量提供外部驱动）。

传统的 SE-Net（Squeeze-and-Excitation）采用两层全连接 `C → C/r → C` 做降维再升维，不仅参数量更大，且降维瓶颈会破坏通道间的直接对应关系。ECA-Net（Wang et al., CVPR 2020）**彻底取消降维全连接层**，改用单个无偏置一维卷积沿通道维度捕获局部跨通道交互，仅需 **1~3 个可学习参数** 即可完成自适应通道加权。

### 5.2 源码逐行解析（`ECALayer`）

```python
# 温度偏差预测/gru+小波+eca/gru.py 第 407–433 行（THI/gru.py 第 390–420 行增加了 max(k_size, 1) 保护）
class ECALayer(nn.Module):
    def __init__(self, channels, gamma=2, b=1):
        super(ECALayer, self).__init__()
        t = int(abs((np.log2(channels) + b) / gamma))
        k_size = t if t % 2 else t + 1
        self.avg_pool = nn.AdaptiveAvgPool1d(1)
        self.conv = nn.Conv1d(1, 1, kernel_size=k_size, padding=(k_size - 1) // 2, bias=False)
        self.sigmoid = nn.Sigmoid()

    def forward(self, x):
        # x: (B, L, C)
        x_permuted = x.permute(0, 2, 1)                      # -> (B, C, L)
        y = self.avg_pool(x_permuted)                        # -> (B, C, 1) 各通道在 36 步内的全局均值
        y = self.conv(y.transpose(-1, -2)).transpose(-1, -2) # (B, 1, C) 过 Conv1d -> (B, C, 1)
        y = self.sigmoid(y)                                  # -> (B, C, 1), 权重落入 (0, 1)
        x_permuted = x_permuted * y.expand_as(x_permuted)    # 沿时间维广播，逐通道缩放
        return x_permuted.permute(0, 2, 1)                   # -> (B, L, C)
```

计算流程可浓缩为三步：
1. **时序全局平均池化（Squeeze）**：对每个通道 $c$ 在 36 个历史时间步上求均值 $\bar{x}_c = \frac{1}{L}\sum_{\tau=1}^L x_{\tau,c}$，汇总该通道在当前 3 小时窗口内的总体响应水平；
2. **通道维一维卷积（Local Cross-Channel Interaction）**：将通道均值向量视为长度 $C$、通道数为 1 的一维信号，用共享核宽 $k$ 的 `Conv1d` 进行局部加权求和；
3. **Sigmoid 门控重标定（Excitation）**：经 $\sigma(\cdot)$ 映射为 $(0, 1)$ 区间内的通道权重 $\omega_c$，广播乘回该通道的所有 36 个时间步，实现“强化关键特征、抑制冗余噪声”。

### 5.3 关键代码洞察：TD 与 THI 的自适应卷积核宽差异

按照原论文 ECA-Net 默认超参数 $\gamma = 2,\; b = 1$：

$$k = \psi(C) = \left|\frac{\log_2(C) + b}{\gamma}\right|_{\text{odd}}$$

实际代入两个模型的输入通道数 $C$ 并对照已保存的 `.pth` 权重，结果如下：

| 模型 | 输入通道数 $C$ | $t = \lfloor(\log_2 C + 1)/2\rfloor$ | 奇偶修正后 $k$ | `eca.conv.weight` 形状 | 实测已训练卷积核权重 | 实际作用机理 |
|---|---|---|---|---|---|---|
| **TD 模型** | **8** | $\lfloor(3.0 + 1)/2\rfloor = 2$ | **$k = 3$** | `(1, 1, 3)`（3 参数） | `[0.1440, 0.0055, -0.2266]` | 每个通道与左右相邻通道构成 3 通道局部差分/交互加权（如相邻的小波子带 `approx`/`detail1`/`detail2` 相互调制） |
| **THI 模型** | **7** | $\lfloor(2.8074 + 1)/2\rfloor = 1$ | **$k = 1$** | `(1, 1, 1)`（1 参数） | `[0.7215]` | 卷积核宽为 1，表现为无邻域混合的**单通道自适应门控** $\omega_c = \sigma(\alpha \cdot \bar{x}_c)$，直接按通道均值动态调节幅值 |

> **要点提示**：因为 `int()` 向下取整，7 通道恰好落在 `t=1 -> k=1` 而 8 通道落在 `t=2 -> k=3`。这一现象直接体现了 ECA 自适应公式在低维表格/时序特征下的边界行为，也解释了为何两个模型在几乎零参数开销下（仅 1~3 个额外参数）仍能带来显著精度提升。

---

## 6. 核心模块三：GRU 时序编码与单值回归头

### 6.1 GRU 门控计算原理

经 ECA 重标定后的序列 $\tilde{\mathbf{X}} \in \mathbb{R}^{B \times 36 \times C}$ 送入单向门控循环单元（GRU）。相较 LSTM（含输入门、遗忘门、输出门与细胞状态 $c_t$），GRU 仅保留**更新门** $z_t$ 与**重置门** $r_t$，参数量减少约 25%，在中小规模农业时序数据（6,700 余训练样本）上更不易过拟合，且对状态快速切换（如风机启停导致的 TD 骤降）响应更敏捷。

在时间步 $t$，其更新方程（论文 Eq. 9–12）为：

$$z_t = \sigma(W_z \tilde{x}_t + U_z h_{t-1} + b_z)$$
$$r_t = \sigma(W_r \tilde{x}_t + U_r h_{t-1} + b_r)$$
$$\tilde{h}_t = \tanh\big(W \tilde{x}_t + U (r_t \odot h_{t-1}) + b_h\big)$$
$$h_t = (1 - z_t) \odot h_{t-1} + z_t \odot \tilde{h}_t$$

- **重置门 $r_t$**：控制丢弃多少历史隐藏状态 $h_{t-1}$，帮助模型在遇到突变扰动时快速摆脱旧状态惯性；
- **更新门 $z_t$**：平衡“保留历史记忆”与“写入新候选状态 $\tilde{h}_t$”，同时捕捉缓变热惯性与短期趋势。

### 6.2 代码结构细节与精确参数量统计

源码中的 `GRUWaveletModel` 采用 `nn.ModuleList` 包装逐层 `nn.GRU(..., num_layers=1, batch_first=True)`，并在每层之后显式接入 `self.dropout`：

```python
# 温度偏差预测/gru+小波+eca/gru.py 第 461–487 行 & THI/gru.py 第 450–476 行
def forward(self, x):
    x = self.eca(x)              # 1. ECA 通道注意力重标定
    out = x
    for gru in self.gru_layers_list:
        out, _ = gru(out)        # 2. 单层 GRU 时序编码 (hidden=128)
        out = self.dropout(out)  # 3. 显式施加 Dropout（即使仅 1 层也生效）
    out_last = out[:, -1, :]     # 4. 仅取最后第 36 步隐藏状态作为全窗口摘要
    return self.fc(out_last)     # 5. Linear(128, 1) 输出未来第 6 步预测值
```

> **为什么要用 `ModuleList` + 外置 `self.dropout`？**
> PyTorch 原生 `nn.GRU(..., num_layers=1, dropout=0.3)` 在 `num_layers == 1` 时会**完全忽略** `dropout` 参数；而源码通过外置 `self.dropout(out)` 使得单层 GRU 也能在输出进入全连接层前获得 Dropout 正则化，同时支持把 `gru_hidden` 设为列表（如 `[128, 64]`）灵活堆叠不同宽度的多层 GRU。

两个最终模型的精确参数量（直接从 `.pth` 权重核验）如下：

| 参数张量 | TD 模型形状 & 参数量 | THI 模型形状 & 参数量 |
|---|---|---|
| `eca.conv.weight` | `(1, 1, 3)` → 3 | `(1, 1, 1)` → 1 |
| `gru_layers_list.0.weight_ih_l0` | `(384, 8)` → 3,072 | `(384, 7)` → 2,688 |
| `gru_layers_list.0.weight_hh_l0` | `(384, 128)` → 49,152 | `(384, 128)` → 49,152 |
| `gru_layers_list.0.bias_ih_l0` / `bias_hh_l0` | `(384,)` × 2 → 768 | `(384,)` × 2 → 768 |
| `fc.weight` / `fc.bias` | `(1, 128)` + `(1,)` → 129 | `(1, 128)` + `(1,)` → 129 |
| **总参数量 / 磁盘体积** | **53,124**（约 0.21 MB） | **52,738**（约 0.21 MB） |

模型极为轻量（约 5.3 万参数），在普通 CPU 上即可实现亚秒级单步在线推理（论文 2.5 节实测单步总耗时约 0.5 s，远小于 5 分钟滚动更新周期）。

---

## 7. 源码级对比：TD 与 THI 两套实现的异同

虽然 TD（`温度偏差预测/gru+小波+eca/gru.py`）与 THI（`THI/gru.py`）使用同一核心框架，但在工程实现细节上存在若干重要差异（THI 脚本是在 TD 基础上进一步严格化防泄漏逻辑的演进版本）：

| 对比维度 | 温度偏差（TD）`温度偏差预测/gru+小波+eca/gru.py` | 温湿指数（THI）`THI/gru.py` |
|---|---|---|
| **预测目标** | `温度偏差`（℃） | `THI`（无量纲） |
| **输入原始特征** | `['日龄', '温度偏差', '外界温度', 'CO2', '目标温度']`（5 维） | `['日龄', 'THI', '当前温度', '目标温度']`（4 维） |
| **小波分解后输入维度** | **8 维**（4 小波 + 4 协变量） | **7 维**（4 小波 + 3 协变量） |
| **ECA 卷积核宽 $k$** | $k = 3$ | $k = 1$ |
| **缺失值填补时机** | 在 8:2 划分**之前**对全表填补（CO₂ 缺失 191 条） | 先按时间 8:2 划分，再在训练/测试集**各自内部**调用 `fill_missing_values()` |
| **训练/验证集划分** | 训练集按 8:2 直接切分，无边界间隔 | 训练集按 8:2 切分，且显式留出 **`gap = time_step + pred_offset - 1 = 41`**，避免滑窗边界样本重叠 |
| **Dropout 比例** | `0.3` | `0.2` |
| **优化器与损失** | Adam (`lr=0.001`), `MSELoss`, `batch_size=32`, `epochs=200` | 相同 |
| **早停策略** | `patience=20`, `min_delta=1e-4` | `patience=10`, `min_delta=0` |
| **外部数据评估归一化** | 脚本尾部额外用全量数据拟合 `new_feature_scaler` 做预览（但**保存进 `.pth` 的仍是严格训练集拟合的 `feature_scaler`/`target_scaler`**） | 外部评估与 `.pth` 保存统一使用严格训练集拟合的 `feature_scaler`/`target_scaler` |
| **检查点附加字段** | 含 `model_state_dict`, `input_dim`, `time_step`, `feature_names`, `wavelet`, `level`, `wavelet_window`, `wavelet_target_col`, `feature_scaler`, `target_scaler`, `no_data_leakage`, `original_features` | 在左侧基础上额外记录 `'model_architecture': 'gru_layers_list'` |

---

## 8. 实验表现、消融协同机理与双指标预警联动

### 8.1 消融与基线对比（论文 Table 8 & Table 9，基于 `data/部分温湿度数据.csv`）

| 模型 | TD MSE | TD MAE | TD RMSE | TD $R^2$ | THI MSE | THI MAE | THI RMSE | THI $R^2$ |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| LSTM | 0.1714 | 0.3297 | 0.4140 | 0.8431 | 0.4341 | 0.4955 | 0.6588 | 0.8332 |
| TCN | 0.2154 | 0.3765 | 0.4641 | 0.8029 | 0.4829 | 0.5687 | 0.6949 | 0.8144 |
| GRU | 0.1628 | 0.3259 | 0.4035 | 0.8510 | 0.3660 | 0.5064 | 0.6050 | 0.8594 |
| ECA–GRU | 0.1287 | 0.2653 | 0.3587 | 0.8822 | 0.2393 | 0.3867 | 0.4892 | 0.9081 |
| Wavelet–GRU | 0.1216 | 0.2706 | 0.3487 | 0.8887 | 0.2466 | 0.4052 | 0.4966 | 0.9053 |
| **Wavelet–ECA–GRU** | **0.0833** | **0.2077** | **0.2886** | **0.9238** | **0.1857** | **0.3326** | **0.4309** | **0.9287** |

### 8.2 三模块协同增效机理

以基础 GRU 为参照：
- **单加 ECA（ECA–GRU）**：TD RMSE 降 11.10%、THI RMSE 降 19.14%——通道重标定能提升对核心变量的响应，但面对未拆分的混合非平稳信号，在突变点附近偶发局部过冲；
- **单加小波（Wavelet–GRU）**：TD RMSE 降 13.58%、THI RMSE 降 17.92%——多尺度分解将慢变趋势与高频扰动解耦，显著减轻极值滞后，但新增 4 个小波通道后未区分频带权重，仍存在冗余干扰；
- **两者联合（Wavelet–ECA–GRU）**：TD 的 MSE/MAE/RMSE 分别下降 **48.83% / 36.27% / 28.48%**（$R^2$ 提升至 **0.9238**），THI 的 MSE/MAE/RMSE 分别下降 **49.26% / 34.32% / 28.78%**（$R^2$ 提升至 **0.9287**）。**小波负责“把混叠频率拆清楚”，ECA 负责“把拆出来的重要频带与关键协变量挑出来加权”，GRU 负责“沿时间轴建模热惯性与滞后动态”**，三者形成从输入表征、通道选择到时序记忆的完整互补闭环。

### 8.3 双指标滚动预警联动（`warning_simulation_v2.py` 与 `eval_warning_v2.py`）

在推理端，系统每获得一个新的 5 分钟聚合点，取最近 36 步同步运行 TD 与 THI 两个 `GRUWaveletECA` 模型，输出未来 30 分钟的预测值 $(\hat{y}^{\text{TD}}_{t+6},\; \hat{y}^{\text{THI}}_{t+6})$，并执行双通道规则判级：

1. **TD 偏热/偏冷预警（`classify_td`）**：
   - 查表 `TEMP_RANGES` 获取当前日龄对应的适宜温度区间 $[T_{\text{lo}}, T_{\text{hi}}]$（如 32–39 日龄为 24–25 ℃）；
   - 由预测偏差还原预测舍温 $\hat{T}_{\text{in}} = \hat{y}^{\text{TD}} + T_{\text{target}}$，叠加预警裕度 `WARN_MARGIN = 2.5` ℃：
     - $\hat{T}_{\text{in}} > T_{\text{hi}} + 2.5$ → **偏热预警（等级 1）**
     - $\hat{T}_{\text{in}} < T_{\text{lo}} - 2.5$ → **偏冷预警（等级 -1）**
     - 其余 → **正常（等级 0）**
2. **THI 湿热风险四级预警（`classify_thi`）**：
   - $\text{THI} < 70$：舒适（0）；$70 \le \text{THI} < 76$：警告（1）；$76 \le \text{THI} < 81$：危险（2）；$\text{THI} \ge 81$：紧急（3）。
3. **综合预警触发**：只要 `td_level != 0` 或 `thi_level >= 1` 即触发预警，并可同时报出偏热/偏冷与 THI 风险等级。在论文 Section 3.5（596 步测试段，`data/warning_simulation_log.csv`）中，TD 正常/偏热实际与预测占比分别为 93.62%/93.29% 与 6.38%/6.71%（分布一致性 **99.66%**），THI 警告级分布一致性达 **100%**。

---

## 9. 工程复现与答辩自查要点

在二次开发或论文答辩时，建议重点留意以下 5 个源码与文档细节：

1. **小波窗口长度口径**：主训练与对比脚本（`TD/THI`）中 `wavelet_window = time_step = 36`；论文 Section 2.3.2 与 Section 2.5 在线延时测试权重（`预警测试/gru_wavelet_eca_db4_level3_window56.pth`）采用 `wavelet_window = 56`，加载推理时应始终优先读取检查点中的 `checkpoint['wavelet_window']` 以保持训练/推理一致。
2. **归一化器使用规范**：线上推理应严格复用检查点中保存的 `checkpoint['feature_scaler']` 与 `checkpoint['target_scaler']`。注意 `warning_simulation_v2.py` 第 630–633 行当前为适配跨批次短数据演示在测试段上重新 `fit` 了 `MinMaxScaler`，若用于严格在线部署，建议改为直接读取检查点内置的 `scaler`。
3. **THI 分级阈值口径统一**：论文正文（Table 5）、`warning_simulation_v2.py` 与 `eval_warning_v2.py` 均采用 **70 / 76 / 81** 划分四级；而规则库原型 `monitoring_warning_system.py` 保留了早期 **74 / 78 / 82** 阈值，引用时以论文及 `warning_simulation_v2.py` 的 **70 / 76 / 81** 为准。
4. **随机种子复现**：`gru.py` 顶部的 `set_seed(...)` 函数默认处于注释状态，如需严格复现完全一致的重新训练曲线，运行前请取消注释并固定随机种子。
5. **模型轻量部署优势**：单模型仅 5.3 万参数、0.21 MB，可在边缘工控机或巡检机器人端侧 CPU 实时运行，满足 5 分钟采样周期下的提前 30 分钟滚动预警需求。
