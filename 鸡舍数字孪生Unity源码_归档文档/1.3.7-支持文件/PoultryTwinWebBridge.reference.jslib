/*
 * PoultryTwinWebBridge.reference.jslib
 *
 * 【重要说明】
 * 原仓库 thesis/鸡舍数字孪生Unity源码 中的 Script/WebGl/PoultryTwinWebBridge.cs (L90-96)
 * 声明了 [DllImport("__Internal")] extern PT_NotifyWeb / PT_IsEmbedded，
 * 但原目录缺少对应的 .jslib 实现文件。
 *
 * 本文件为严格依据 PoultryTwinWebBridge.cs (L12, L90-96, L1002-1003) 与
 * Script/WebGL导入Vue使用教程.md 编写的参考补丁实现。
 * 构建 WebGL 前，请将本文件复制并重命名为：
 *   Assets/Plugins/WebGL/PoultryTwinWebBridge.jslib
 */
mergeInto(LibraryManager.library, {
  /**
   * Unity -> 宿主 Web 派发事件
   * 对应 C#: private static extern void PT_NotifyWeb(string type, string json, string targetOrigin);
   */
  PT_NotifyWeb: function (typePtr, jsonPtr, targetOriginPtr) {
    var type = UTF8ToString(typePtr);
    var json = UTF8ToString(jsonPtr);
    var targetOrigin = UTF8ToString(targetOriginPtr) || "*";

    var payload;
    try {
      payload = json ? JSON.parse(json) : {};
    } catch (e) {
      payload = { raw: json };
    }

    var message = {
      source: "poultry-twin",
      type: type,
      payload: payload
    };

    try {
      if (window.parent && window.parent !== window) {
        window.parent.postMessage(message, targetOrigin);
      } else {
        window.postMessage(message, targetOrigin);
      }
    } catch (err) {
      if (typeof console !== "undefined" && console.warn) {
        console.warn("[PoultryTwinWebBridge] postMessage failed:", err);
      }
    }
  },

  /**
   * 检测当前 WebGL 页面是否运行在 iframe 嵌入模式
   * 对应 C#: private static extern int PT_IsEmbedded();
   * 返回值: 1 表示嵌入在 iframe 中，0 表示顶层窗口独立运行
   */
  PT_IsEmbedded: function () {
    try {
      return window.parent && window.parent !== window ? 1 : 0;
    } catch (e) {
      // 跨域 iframe 访问 window.parent 属性抛 SecurityError 时同样说明处于嵌入态
      return 1;
    }
  }
});
