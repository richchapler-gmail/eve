(function () {
    "use strict";

    // Loaded before the renderer so even a syntax error in graph.js reaches the host overlay.
    function report(message) {
        var host = window.chrome && window.chrome.webview;
        if (host) host.postMessage({ kind: "renderFailed", message: message });
    }

    window.addEventListener("error", function (event) {
        var message = event.error && event.error.stack
            ? String(event.error.stack)
            : String(event.message || "Graph resource failed to load") + " at "
                + (event.filename || (event.target && event.target.src) || "unknown resource")
                + ":" + (event.lineno || 0) + ":" + (event.colno || 0);
        report(message);
    }, true);

    window.addEventListener("unhandledrejection", function (event) {
        report(String(event.reason && event.reason.stack ? event.reason.stack : event.reason));
    });
})();
