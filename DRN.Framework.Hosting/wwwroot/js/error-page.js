/*
This file is licensed to you under the MIT license.
Source code in this file is derived from https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Middleware/Diagnostics/src/DeveloperExceptionPage/

http://localhost:5998/_content/DRN.Framework.Hosting/js/error-page.js
*/

(function (document) {
    "use strict";

    function setHidden(elements, hidden) {
        for (const el of elements) {
            el.hidden = hidden;
        }
    }

    function toggleHidden(elements) {
        let visible = false;
        for (const el of elements) {
            el.hidden = !el.hidden;
            visible = visible || !el.hidden;
        }
        return visible;
    }

    function toggleFrame(button) {
        const frameId = button.getAttribute("data-frameId");
        const frameEl = frameId ? document.getElementById(frameId) : null;
        if (!frameEl) {
            return;
        }

        const expanded = toggleHidden(frameEl.querySelectorAll(".source .collapsible"));
        button.textContent = expanded ? "-" : "+";
        button.setAttribute("aria-expanded", String(expanded));
    }

    setHidden(document.querySelectorAll(".rawExceptionDetails"), true);
    setHidden(document.querySelectorAll(".collapsible"), true);
    setHidden(document.querySelectorAll(".page"), true);
    setHidden(document.querySelectorAll("#stackpage"), false);

    for (const button of document.querySelectorAll(".expandCollapseButton")) {
        button.addEventListener("click", function () {
            toggleFrame(this);
        });
    }

    for (const button of document.querySelectorAll("#header button")) {
        button.addEventListener("click", function () {
            const previous = document.querySelector('#header button[aria-pressed="true"]');
            if (previous === this) {
                return;
            }
            if (previous) {
                const previousPage = document.getElementById(previous.getAttribute("aria-controls") || "");
                if (previousPage) {
                    previousPage.hidden = true;
                }
                previous.setAttribute("aria-pressed", "false");
            }

            const nextPage = document.getElementById(this.getAttribute("aria-controls") || "");
            if (nextPage) {
                nextPage.hidden = false;
            }
            this.setAttribute("aria-pressed", "true");
        });
    }

    for (const button of document.querySelectorAll(".showRawException")) {
        button.addEventListener("click", function () {
            const detailId = this.getAttribute("data-exceptionDetailId");
            const detailEl = detailId ? document.getElementById(detailId) : null;
            if (!detailEl) {
                return;
            }

            const expanded = toggleHidden([detailEl]);
            this.setAttribute("aria-expanded", String(expanded));
        });
    }
})(window.document);
