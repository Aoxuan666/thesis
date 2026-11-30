mergeInto(LibraryManager.library, {
  DownloadExcelFile: function (dataPtr, length, fileNamePtr) {
    var fileName = UTF8ToString(fileNamePtr);
    var bytes = HEAPU8.slice(dataPtr, dataPtr + length);
    var blob = new Blob([bytes], {
      type: "application/vnd.ms-excel;charset=utf-8"
    });
    var url = URL.createObjectURL(blob);
    var anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = fileName;
    document.body.appendChild(anchor);
    anchor.click();
    document.body.removeChild(anchor);
    setTimeout(function () {
      URL.revokeObjectURL(url);
    }, 1000);
  }
});
