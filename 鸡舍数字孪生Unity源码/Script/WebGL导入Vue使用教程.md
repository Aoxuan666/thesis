# Unity WebGL 导入 Vue 使用教程

本文介绍如何将 Unity WebGL 项目部署到 Vue 项目中，并实现加载状态、页面按钮控制、Unity 与 Vue 双向通信。示例以 Vue 3 + Vite 为例，Unity 版本以 2021.3 LTS 及以上为参考。

## 一、整体方案

Unity WebGL 构建后不是一个单独的 `.js` 文件，而是一组需要通过 HTTP 服务器访问的静态资源，通常包括：

```text
Build/
  *.loader.js
  *.framework.js
  *.wasm
  *.data
TemplateData/
index.html
```

推荐有两种集成方式：

| 方案 | 适用场景 | 优点 | 注意事项 |
| --- | --- | --- | --- |
| iframe 嵌入 | 先快速接入、Unity 页面较完整 | 改动小、稳定、隔离性好 | Vue 与 Unity 通信需要 `postMessage` |
| Vue 直接加载 Loader | 需要高度定制 Vue 页面和 Unity 容器 | 页面融合度高、通信直接 | 需要处理 Loader、路径、销毁和浏览器兼容性 |

如果 Unity 已经有完整的 HUD、机器人控制面板和场景交互，建议先使用 iframe 方案；如果需要把 Unity 作为 Vue 页面中的一个功能模块，再使用直接加载方案。

## 二、Unity WebGL 构建

### 1. 切换平台

在 Unity 中打开：

```text
File → Build Settings → WebGL → Switch Platform
```

然后打开：

```text
Edit → Project Settings → Player → WebGL
```

### 2. 推荐设置

在 Player Settings 中检查：

```text
Resolution and Presentation
  Default Canvas Width / Height：按页面设计设置，例如 1280 × 720
  Run In Background：按需求开启

Publishing Settings
  Compression Format：开发调试可选 Disabled；生产环境可选 Brotli 或 Gzip
  Decompression Fallback：如果服务器无法配置正确响应头，可开启
  Data Caching：建议开启
  Name Files As Hashes：生产环境建议开启
```

如果选择 Brotli 或 Gzip，服务器必须返回正确的 `Content-Encoding` 和 MIME 类型。配置不正确时，常见现象是 `.wasm`、`.data` 或 `.framework.js` 加载失败。

### 3. 构建并导出

```text
File → Build Settings → Build
```

建议将构建结果放到 Vue 项目之外的独立目录，例如：

```text
vue-project/
  public/
    unity/
      Build/
      TemplateData/
      index.html
```

不要直接双击 Unity 导出的 `index.html`。WebGL 必须通过 HTTP 或 HTTPS 访问，`file://` 方式通常会因为浏览器安全策略导致资源加载失败。

## 三、方案 A：使用 iframe 快速嵌入

### 1. 放置 Unity 文件

将 Unity WebGL 导出的全部文件复制到 Vue 的 `public/unity/` 目录：

```text
public/unity/index.html
public/unity/Build/...
public/unity/TemplateData/...
```

### 2. 创建 Vue 组件

新建 `src/components/UnityFrame.vue`：

```vue
<template>
  <section class="unity-wrapper">
    <iframe
      ref="frameRef"
      class="unity-frame"
      src="/unity/index.html"
      title="Unity WebGL 场景"
      allow="fullscreen; autoplay"
      @load="handleLoad"
    />
    <div v-if="loading" class="loading-mask">Unity 正在加载...</div>
  </section>
</template>

<script setup>
import { onBeforeUnmount, ref } from 'vue'

const frameRef = ref(null)
const loading = ref(true)

function handleLoad() {
  loading.value = false
}

function sendToUnity(message) {
  frameRef.value?.contentWindow?.postMessage(
    { source: 'vue', type: 'robot-command', payload: message },
    window.location.origin
  )
}

function handleUnityMessage(event) {
  if (event.origin !== window.location.origin) return
  if (event.data?.source !== 'unity') return

  if (event.data.type === 'robot-status') {
    console.log('机器人状态：', event.data.payload)
  }
}

window.addEventListener('message', handleUnityMessage)

onBeforeUnmount(() => {
  window.removeEventListener('message', handleUnityMessage)
})

defineExpose({ sendToUnity })
</script>

<style scoped>
.unity-wrapper {
  position: relative;
  width: 100%;
  aspect-ratio: 16 / 9;
  min-height: 480px;
  background: #20252b;
  overflow: hidden;
}

.unity-frame {
  display: block;
  width: 100%;
  height: 100%;
  border: 0;
}

.loading-mask {
  position: absolute;
  inset: 0;
  display: grid;
  place-items: center;
  color: #fff;
  background: rgba(0, 0, 0, .35);
}
</style>
```

### 3. 在 Vue 页面中使用

```vue
<template>
  <UnityFrame ref="unityRef" />
  <button @click="moveRobot">向前移动</button>
</template>

<script setup>
import { ref } from 'vue'
import UnityFrame from '@/components/UnityFrame.vue'

const unityRef = ref(null)

function moveRobot() {
  unityRef.value?.sendToUnity({ action: 'move', direction: 'forward' })
}
</script>
```

### 4. Unity 接收 Vue 消息

Unity WebGL 页面中可以使用 `window.message` 监听来自父页面的消息。可以把以下 JavaScript 放到 Unity WebGL 模板的页面脚本中，或通过 `.jslib` 暴露给 C#：

```javascript
window.addEventListener('message', function (event) {
  if (event.origin !== window.location.origin) return
  if (!event.data || event.data.source !== 'vue') return

  var message = event.data
  if (message.type === 'robot-command') {
    // 根据 message.payload.action 调用 Unity 内部控制逻辑
    // 例如：发送给场景中的 RobotSceneController
    console.log('Vue command:', message.payload)
  }
})
```

生产环境不要直接信任所有来源，应将 `event.origin` 限制为实际 Vue 域名。

## 四、方案 B：Vue 直接加载 Unity Loader

直接加载适合需要把 Unity 容器和 Vue 控件放在同一页面中的场景。

### 1. 复制构建文件

将 Unity 的 `Build` 和 `TemplateData` 复制到：

```text
public/unity/Build/
public/unity/TemplateData/
```

### 2. 创建 UnityWebGL.vue

```vue
<template>
  <div ref="containerRef" class="unity-container">
    <canvas ref="canvasRef" class="unity-canvas" tabindex="-1" />
    <div v-if="loading" class="loading-mask">
      加载中 {{ progress }}%
    </div>
  </div>
</template>

<script setup>
import { onBeforeUnmount, onMounted, ref } from 'vue'

const canvasRef = ref(null)
const containerRef = ref(null)
const loading = ref(true)
const progress = ref(0)
let unityInstance = null
let resizeObserver = null

function loadScript(url) {
  return new Promise((resolve, reject) => {
    const script = document.createElement('script')
    script.src = url
    script.onload = resolve
    script.onerror = reject
    document.body.appendChild(script)
  })
}

async function startUnity() {
  await loadScript('/unity/Build/my-project.loader.js')

  const config = {
    dataUrl: '/unity/Build/my-project.data',
    frameworkUrl: '/unity/Build/my-project.framework.js',
    codeUrl: '/unity/Build/my-project.wasm',
    streamingAssetsUrl: 'StreamingAssets',
    companyName: 'YourCompany',
    productName: 'YourProduct',
    productVersion: '1.0.0'
  }

  unityInstance = await window.createUnityInstance(
    canvasRef.value,
    config,
    (value) => {
      progress.value = Math.round(value * 100)
    }
  )

  loading.value = false
}

function sendMessage(gameObject, method, value = '') {
  if (!unityInstance) return
  unityInstance.SendMessage(gameObject, method, value)
}

function resizeCanvas() {
  const container = containerRef.value
  if (!container || !canvasRef.value) return
  canvasRef.value.width = container.clientWidth
  canvasRef.value.height = container.clientHeight
}

onMounted(async () => {
  resizeObserver = new ResizeObserver(resizeCanvas)
  resizeObserver.observe(containerRef.value)
  resizeCanvas()
  await startUnity()
})

onBeforeUnmount(() => {
  resizeObserver?.disconnect()
  // Unity 2021+ 通常支持 Quit；如果当前版本没有该方法，可只移除 canvas。
  unityInstance?.Quit?.()
  unityInstance = null
})

defineExpose({ sendMessage })
</script>

<style scoped>
.unity-container {
  position: relative;
  width: 100%;
  height: min(72vh, 800px);
  min-height: 480px;
  background: #111;
}

.unity-canvas {
  display: block;
  width: 100%;
  height: 100%;
}

.loading-mask {
  position: absolute;
  inset: 0;
  display: grid;
  place-items: center;
  color: white;
  background: #1b2228;
}
</style>
```

注意：`my-project.loader.js`、`my-project.data`、`my-project.framework.js` 和 `my-project.wasm` 必须替换为 Unity 实际导出的文件名。Vite 会把 `public` 目录内容原样复制到站点根目录，因此运行时路径以 `/unity/` 开头。

### 3. Vue 调用 Unity C# 方法

Unity 中创建一个挂载在场景对象上的脚本：

```csharp
using UnityEngine;

public class VueCommandReceiver : MonoBehaviour
{
    public RobotSceneController robot;

    public void MoveForward(string value)
    {
        robot?.MoveByCommand("forward");
    }

    public void SetLanguage(string language)
    {
        bool english = language == "en";
        PoultryTwinHUDLanguageSwitcher.Language languageValue = english
            ? PoultryTwinHUDLanguageSwitcher.Language.English
            : PoultryTwinHUDLanguageSwitcher.Language.Chinese;

        FindObjectOfType<PoultryTwinHUDLanguageSwitcher>()?.ApplyLanguage(languageValue);
    }
}
```

Vue 中调用：

```javascript
unityRef.value?.sendMessage('VueCommandReceiver', 'MoveForward', '')
unityRef.value?.sendMessage('VueCommandReceiver', 'SetLanguage', 'en')
```

`SendMessage` 的第一个参数必须是场景中 GameObject 的名称，第二个参数必须是组件上的 public 方法名，第三个参数只能传字符串、数字或空值。复杂对象建议使用 JSON 字符串。

## 五、Unity 主动向 Vue 发送数据

### 1. Unity C# 声明 WebGL JavaScript 函数

```csharp
using System.Runtime.InteropServices;
using UnityEngine;

public class VueBridge : MonoBehaviour
{
#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void NotifyVue(string type, string json);
#endif

    public void SendRobotStatus(float x, float y, float heading, float speed)
    {
        string json = JsonUtility.ToJson(new RobotStatus
        {
            x = x,
            y = y,
            heading = heading,
            speed = speed
        });

#if UNITY_WEBGL && !UNITY_EDITOR
        NotifyVue("robot-status", json);
#endif
    }

    [System.Serializable]
    private class RobotStatus
    {
        public float x;
        public float y;
        public float heading;
        public float speed;
    }
}
```

### 2. 创建 WebGL 插件

新建：

```text
Assets/Plugins/WebGL/VueBridge.jslib
```

内容如下：

```javascript
mergeInto(LibraryManager.library, {
  NotifyVue: function (typePtr, jsonPtr) {
    var type = UTF8ToString(typePtr)
    var json = UTF8ToString(jsonPtr)

    window.parent.postMessage({
      source: 'unity',
      type: type,
      payload: JSON.parse(json)
    }, window.location.origin)
  }
})
```

如果 Unity 通过 iframe 嵌入，`window.parent` 会将消息发送给 Vue 页面；如果 Unity 直接加载在当前页面，仍可改为 `window.postMessage`。

### 3. Vue 接收数据

```javascript
function handleUnityMessage(event) {
  if (event.origin !== window.location.origin) return
  if (event.data?.source !== 'unity') return

  if (event.data.type === 'robot-status') {
    robotStatus.value = event.data.payload
  }
}

window.addEventListener('message', handleUnityMessage)
```

## 六、部署配置

### Vite 开发环境

```bash
npm install
npm run dev
```

通过 `http://localhost:5173` 访问，不要通过文件管理器直接打开页面。

### Nginx 示例

```nginx
server {
    listen 80;
    server_name example.com;
    root /var/www/vue-project/dist;

    location / {
        try_files $uri $uri/ /index.html;
    }

    location /unity/ {
        try_files $uri =404;
        add_header Cross-Origin-Opener-Policy same-origin;
        add_header Cross-Origin-Embedder-Policy require-corp;
    }

    # 如果 Unity 构建选择 Brotli/Gzip，请按实际文件扩展名配置。
    # 不确定服务器配置时，Unity Publishing Settings 可先使用 Disabled。
}
```

启用 COOP/COEP 之前，应确认 Unity 构建和页面中的第三方资源都支持跨源隔离；否则可能导致纹理、脚本或 iframe 无法加载。

## 七、常见问题排查

### 1. 页面空白或一直 Loading

- 检查浏览器 Network 中 `.loader.js`、`.data`、`.framework.js`、`.wasm` 是否返回 200。
- 检查 `dataUrl`、`frameworkUrl`、`codeUrl` 是否与实际文件名一致。
- 确认 Unity 文件位于 Vue 的 `public/unity/`，不是 `src/assets/`。
- 确认通过 HTTP/HTTPS 访问，而不是 `file://`。

### 2. `.wasm` 或 `.data` 加载失败

- 检查服务器 MIME 类型：`.wasm` 应返回 `application/wasm`。
- 如果开启 Brotli/Gzip，检查 `Content-Encoding` 是否匹配实际压缩文件。
- 开发阶段可将 Unity Compression Format 设置为 Disabled，先排除压缩配置问题。

### 3. Vue 按钮调用不到 Unity

- `SendMessage` 的 GameObject 名称必须完全一致。
- 方法必须是 `public`，参数类型建议使用 `string`、`float`、`int` 或无参数。
- Unity 实例还未完成加载时不要调用 `SendMessage`。
- iframe 方案使用 `postMessage`；直接加载方案使用 `unityInstance.SendMessage`，两者不要混用。

### 4. Unity 能加载但无法全屏或无法接收键盘

- iframe 增加 `allow="fullscreen; autoplay"`。
- 点击 Unity canvas 后再测试键盘输入。
- 检查 Vue 外层容器是否有 `pointer-events: none` 或遮挡层。

### 5. 页面切换后 Unity 仍占用资源

- 组件卸载时调用 `unityInstance.Quit?.()`。
- 移除 `ResizeObserver`、`message` 监听器和定时器。
- 如果使用 iframe，销毁组件时移除 iframe 或将 `src` 设为空。

## 八、推荐项目目录

```text
vue-project/
├─ public/
│  └─ unity/
│     ├─ Build/
│     ├─ TemplateData/
│     └─ index.html              # 仅 iframe 方案使用
├─ src/
│  ├─ components/
│  │  ├─ UnityFrame.vue
│  │  └─ UnityWebGL.vue
│  └─ views/
│     └─ DigitalTwinView.vue
└─ package.json
```

## 九、上线前检查清单

- [ ] Unity 使用 WebGL 平台完成构建。
- [ ] Vue 通过 HTTP/HTTPS 访问 Unity，而不是 `file://`。
- [ ] Unity 构建文件全部放在 `public/unity/`。
- [ ] Loader、data、framework 和 wasm 文件名与配置一致。
- [ ] 服务器 MIME 类型和压缩响应头正确。
- [ ] `postMessage` 校验了 `event.origin`。
- [ ] `SendMessage` 的 GameObject 和方法名与 Unity 场景一致。
- [ ] Unity 加载完成后再发送控制命令。
- [ ] Vue 路由切换时释放 Unity 实例和事件监听。
- [ ] 在 Chrome、Edge 和目标部署环境分别测试。

## 十、结论

对于已有完整 Unity 场景和控制面板的项目，优先采用 iframe，能够快速完成部署并减少 Vue 对 Unity 内部结构的耦合；当需要统一页面布局、统一权限和统一状态管理时，再切换为 Vue 直接加载 Loader。无论采用哪种方式，都应将资源路径、压缩响应头和双向通信协议作为上线前的重点检查项。
