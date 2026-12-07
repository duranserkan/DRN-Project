/*
This file is licensed to you under the MIT license.
Source code in this file is derived from https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Middleware/Diagnostics/src/DeveloperExceptionPage/

*/

(function (document) {
    "use strict";

    function showLogs(page) {
        const data = document.getElementById("exception-log-data");
        if (!data) return;
        JSONEditor.ace.config.setDefaultValue("session", "useWorker", false);
        const editor = new JSONEditor(page, { mode: "code", onEditable: () => false });
        editor.set(JSON.parse(data.textContent));
        page.querySelector("button.jsoneditor-repair")?.remove();
        data.remove();
    }

    function selectPage(button, page) {
        const previous = document.querySelector('#header button[aria-pressed="true"]');
        if (previous === button) return;
        if (previous) {
            const previousPage = document.getElementById(previous.getAttribute("aria-controls"));
            if (previousPage) previousPage.hidden = true;
            previous.setAttribute("aria-pressed", "false");
        }
        page.hidden = false;
        button.setAttribute("aria-pressed", "true");
        if (page.id === "logpage") showLogs(page);
    }

    document.addEventListener("click", event => {
        if (!(event.target instanceof Element)) return;
        const button = event.target.closest("button");
        if (!button) return;
        if (button.matches(".expandCollapseButton")) {
            const expanded = button.getAttribute("aria-expanded") !== "true";
            for (const part of button.closest(".frame")?.querySelectorAll(".collapsible") ?? []) part.hidden = !expanded;
            button.textContent = expanded ? "-" : "+";
            button.setAttribute("aria-expanded", String(expanded));
            return;
        }
        const id = button.getAttribute("aria-controls");
        const target = id && document.getElementById(id);
        if (!target) return;
        if (button.matches("#header button")) selectPage(button, target);
        else if (button.matches(".showRawException")) {
            target.hidden = !target.hidden;
            button.setAttribute("aria-expanded", String(!target.hidden));
        }
    });
})(window.document);
