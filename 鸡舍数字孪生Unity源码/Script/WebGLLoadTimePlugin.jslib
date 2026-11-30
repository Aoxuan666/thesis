mergeInto(LibraryManager.library, {
  WebGLLoadTime_GetPageSeconds: function () {
    if (typeof performance !== "undefined" && typeof performance.now === "function") {
      return performance.now() / 1000.0;
    }

    if (
      typeof performance !== "undefined" &&
      performance.timing &&
      performance.timing.navigationStart
    ) {
      return (Date.now() - performance.timing.navigationStart) / 1000.0;
    }

    return 0.0;
  }
});
