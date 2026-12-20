(function () {
    "use strict";

    function ready(fn) {
        if (document.readyState !== "loading") fn();
        else document.addEventListener("DOMContentLoaded", fn);
    }

    function baseUrl() {
        var value = (document.body && document.body.getAttribute("data-base-url")) || "/";
        return value.endsWith("/") ? value : value + "/";
    }

    function csrfToken() {
        var meta = document.querySelector('meta[name="csrf-token"]');
        return meta ? meta.getAttribute("content") || "" : "";
    }

    function makeSpinner() {
        var spinner = document.createElement("span");
        spinner.className = "spinner";
        spinner.setAttribute("aria-hidden", "true");
        return spinner;
    }

    function setBusy(button, busy) {
        if (!button) return;
        if (busy) {
            button.disabled = true;
            button.setAttribute("aria-busy", "true");
            if (!button.querySelector(".spinner")) button.insertBefore(makeSpinner(), button.firstChild);
        } else {
            button.disabled = false;
            button.removeAttribute("aria-busy");
            var spinner = button.querySelector(".spinner");
            if (spinner) spinner.remove();
        }
    }

    /* ---------- Toasts ---------- */
    var toastIconClass = {
        success: "bi-check-circle-fill text-success",
        error: "bi-exclamation-octagon-fill text-danger",
        warning: "bi-exclamation-triangle-fill text-warning",
        info: "bi-info-circle-fill text-primary"
    };

    function toastStack() {
        var stack = document.querySelector(".toast-stack");
        if (!stack) {
            stack = document.createElement("div");
            stack.className = "toast-stack";
            stack.setAttribute("aria-live", "polite");
            document.body.appendChild(stack);
        }
        return stack;
    }

    function armToast(item, timeout) {
        if (item._toastCleanup) item._toastCleanup();
        if (!timeout || timeout <= 0) return;

        var remaining = timeout;
        var startedAt = 0;
        var timer = null;

        function start() {
            startedAt = Date.now();
            timer = window.setTimeout(function () { item.remove(); }, remaining);
        }
        function pause() {
            if (timer === null) return;
            window.clearTimeout(timer);
            timer = null;
            remaining = Math.max(0, remaining - (Date.now() - startedAt));
        }
        function resume() {
            if (timer !== null || remaining <= 0) return;
            start();
        }

        item.addEventListener("mouseenter", pause);
        item.addEventListener("mouseleave", resume);
        item.addEventListener("focusin", pause);
        item.addEventListener("focusout", resume);
        item._toastCleanup = function () {
            if (timer !== null) window.clearTimeout(timer);
            item.removeEventListener("mouseenter", pause);
            item.removeEventListener("mouseleave", resume);
            item.removeEventListener("focusin", pause);
            item.removeEventListener("focusout", resume);
        };
        start();
    }

    function initToastItem(item, timeout) {
        item.setAttribute("data-message", (item.textContent || "").trim());
        var close = item.querySelector(".toast-close");
        if (close) {
            close.addEventListener("click", function () {
                if (item._toastCleanup) item._toastCleanup();
                item.remove();
            });
        }
        armToast(item, timeout);
    }

    function showToast(message, kind, timeout) {
        if (!message) return null;
        kind = kind || "info";
        var stack = toastStack();

        // Deduplicate identical visible messages and give the existing one full time.
        var existing = Array.prototype.slice.call(stack.querySelectorAll(".toast-item")).find(function (el) {
            return el.getAttribute("data-message") === message && el.classList.contains(kind);
        });
        if (existing) {
            armToast(existing, timeout === undefined ? (kind === "error" ? 0 : 8000) : timeout);
            return existing;
        }

        var item = document.createElement("div");
        item.className = "toast-item " + kind;
        item.setAttribute("role", kind === "error" ? "alert" : "status");

        var icon = document.createElement("i");
        icon.setAttribute("aria-hidden", "true");
        icon.className = "bi " + (toastIconClass[kind] || toastIconClass.info);

        var text = document.createElement("span");
        text.textContent = message;

        var close = document.createElement("button");
        close.type = "button";
        close.className = "toast-close";
        close.setAttribute("aria-label", "Dismiss");
        close.innerHTML = '<i class="bi bi-x-lg" aria-hidden="true"></i>';

        item.appendChild(icon);
        item.appendChild(text);
        item.appendChild(close);
        stack.appendChild(item);

        var resolvedTimeout = timeout === undefined ? (kind === "error" ? 0 : 8000) : timeout;
        initToastItem(item, resolvedTimeout);
        return item;
    }

    /* ---------- Sidebar ---------- */
    function initSidebar() {
        var toggle = document.querySelector("[data-nav-toggle]");
        var sidebar = document.querySelector(".sidebar");
        var backdrop = document.querySelector(".sidebar-backdrop");
        if (!toggle || !sidebar) return;

        var mobile = window.matchMedia("(max-width: 992px)");

        function focusable() {
            return sidebar.querySelector('a[href], button:not([disabled]), input, select, textarea, [tabindex]:not([tabindex="-1"])');
        }

        function setOpen(open, returnFocus) {
            sidebar.classList.toggle("open", open);
            if (backdrop) backdrop.classList.toggle("show", open);
            document.body.classList.toggle("nav-open", open && mobile.matches);
            toggle.setAttribute("aria-expanded", open ? "true" : "false");
            toggle.setAttribute("aria-label", open ? "Close navigation menu" : "Open navigation menu");

            if (mobile.matches) {
                if (open) {
                    sidebar.removeAttribute("inert");
                    sidebar.setAttribute("aria-hidden", "false");
                    var first = focusable();
                    if (first) first.focus();
                } else {
                    sidebar.setAttribute("inert", "");
                    sidebar.setAttribute("aria-hidden", "true");
                    if (returnFocus) toggle.focus();
                }
            } else {
                sidebar.removeAttribute("inert");
                sidebar.removeAttribute("aria-hidden");
            }
        }

        function syncViewport() {
            setOpen(false, false);
        }

        toggle.addEventListener("click", function () {
            setOpen(!sidebar.classList.contains("open"), true);
        });
        if (backdrop) backdrop.addEventListener("click", function () { setOpen(false, true); });
        document.addEventListener("keydown", function (e) {
            if (e.key === "Escape" && sidebar.classList.contains("open")) setOpen(false, true);
        });
        if (mobile.addEventListener) mobile.addEventListener("change", syncViewport);
        else if (mobile.addListener) mobile.addListener(syncViewport);

        // On desktop the sidebar is always available; on mobile start closed.
        if (mobile.matches) setOpen(false, false);
        else {
            sidebar.removeAttribute("inert");
            sidebar.removeAttribute("aria-hidden");
        }
    }

    /* ---------- Accessible confirmation dialog ---------- */
    function initConfirmDialog() {
        var dialog = document.getElementById("confirm-dialog");
        var title = document.getElementById("confirm-dialog-title");
        var messageEl = document.getElementById("confirm-dialog-message");
        var pending = null;

        if (dialog) {
            dialog.addEventListener("close", function () {
                var request = pending;
                pending = null;
                if (!request || dialog.returnValue !== "confirm") return;
                var form = request.form;
                var submitter = request.submitter;
                form.dataset.confirmed = "1";
                if (submitter && form.contains(submitter)) form.requestSubmit(submitter);
                else form.requestSubmit();
            });
        }

        function canConfirm() {
            return !!(dialog && typeof dialog.showModal === "function");
        }

        function openConfirm(message, form, submitter) {
            if (title) title.textContent = (submitter && submitter.getAttribute("data-confirm-title")) || form.getAttribute("data-confirm-title") || "Confirm action";
            var okLabel = (submitter && submitter.getAttribute("data-confirm-ok")) || form.getAttribute("data-confirm-ok");
            var okButton = dialog.querySelector("[data-confirm-ok]");
            if (okButton) okButton.textContent = okLabel || "Confirm";
            if (messageEl) messageEl.textContent = message;
            dialog.returnValue = "";
            pending = { form: form, submitter: submitter };
            dialog.showModal();
        }

        document.addEventListener("submit", function (e) {
            var form = e.target;
            if (!(form instanceof HTMLFormElement)) return;
            // The confirmation dialog's own method="dialog" form is not a data form.
            if (form.closest("dialog")) return;

            if (form.dataset.confirmed === "1") {
                delete form.dataset.confirmed;
            } else {
                var message = (e.submitter && e.submitter.getAttribute("data-confirm")) || form.getAttribute("data-confirm");
                var uncheckedName = form.getAttribute("data-confirm-unchecked");
                if (!message && uncheckedName) {
                    var box = form.querySelector('input[name="' + uncheckedName + '"]');
                    if (box && box.type === "checkbox" && !box.checked) {
                        message = form.getAttribute("data-confirm-unchecked-message");
                    }
                }
                if (message && canConfirm()) {
                    e.preventDefault();
                    openConfirm(message, form, e.submitter);
                    return;
                }
            }

            if (form.dataset.submitting === "1") {
                e.preventDefault();
                return;
            }
            form.dataset.submitting = "1";

            // Runs after client-side validation has had its say; keeps dimensions stable.
            window.setTimeout(function () {
                if (e.defaultPrevented) {
                    delete form.dataset.submitting;
                    return;
                }
                form.querySelectorAll('button[type="submit"], input[type="submit"]').forEach(function (button) {
                    if (button.disabled) return;
                    setBusy(button, true);
                });
            }, 0);
        });

        // If client-side validation blocks a submit, allow trying again later.
        document.addEventListener("invalid", function (e) {
            var form = e.target && e.target.form;
            if (!form) return;
            delete form.dataset.submitting;
            delete form.dataset.confirmed;
        }, true);
    }

    /* ---------- Dirty form guard ---------- */
    function initDirtyGuards() {
        document.querySelectorAll("form[data-dirty-guard]").forEach(function (form) {
            var initial = serializeForm(form);
            var dirty = false;

            function check() {
                var changed = serializeForm(form) !== initial;
                if (changed && !dirty) {
                    dirty = true;
                    form.setAttribute("data-dirty", "true");
                }
            }

            form.addEventListener("input", check);
            form.addEventListener("change", check);

            form.addEventListener("submit", function (e) {
                // A confirmation dialog or client-side validation may prevent the
                // default after this handler. Wait until propagation finishes.
                Promise.resolve().then(function () {
                    if (!e.defaultPrevented) {
                        dirty = false;
                        delete form.dataset.dirty;
                    }
                });
            });

            window.addEventListener("beforeunload", function (e) {
                if (!dirty) return;
                e.preventDefault();
                e.returnValue = "";
            });
        });

        function serializeForm(form) {
            var parts = [];
            new FormData(form).forEach(function (value, key) {
                if (typeof value === "string") parts.push(key + "=" + value);
                else if (value && typeof value.name === "string") parts.push(key + "=" + value.name + ":" + value.size);
            });
            return parts.join("&");
        }
    }

    /* ---------- Validation accessibility ---------- */
    function initValidationAccessibility() {
        var counter = 0;

        function messageFor(span) {
            return (span.textContent || "").replace(/\s+/g, " ").trim();
        }

        function fieldInput(span) {
            var forName = span.getAttribute("data-valmsg-for");
            var form = span.closest("form");
            var input = null;
            if (forName && form) {
                input = form.querySelector('[name="' + forName.replace(/"/g, '\\"') + '"]');
            }
            if (!input && span.parentElement) {
                input = span.parentElement.querySelector("input, select, textarea");
            }
            return input;
        }

        function syncSpan(span) {
            var input = fieldInput(span);
            if (!input) return;
            var id = span.id;
            if (!id) {
                counter += 1;
                id = "validation-" + (span.getAttribute("data-valmsg-for") || counter).replace(/[^a-zA-Z0-9_-]/g, "-");
                span.id = id;
            }
            var message = messageFor(span);
            var describedBy = (input.getAttribute("aria-describedby") || "").split(/\s+/).filter(Boolean);
            var index = describedBy.indexOf(id);
            if (message) {
                input.setAttribute("aria-invalid", "true");
                if (index === -1) describedBy.push(id);
            } else {
                input.removeAttribute("aria-invalid");
                if (index !== -1) describedBy.splice(index, 1);
            }
            if (describedBy.length) input.setAttribute("aria-describedby", describedBy.join(" "));
            else input.removeAttribute("aria-describedby");
        }

        document.querySelectorAll(".validation").forEach(function (span) {
            syncSpan(span);
            var observer = new MutationObserver(function () { syncSpan(span); });
            observer.observe(span, { childList: true, characterData: true, subtree: true });
        });

        document.querySelectorAll(".field").forEach(function (field) {
            if (!field.querySelector(".req")) return;
            field.querySelectorAll("input, select, textarea").forEach(function (input) {
                if (input.type !== "hidden" && !input.hasAttribute("aria-required")) {
                    input.setAttribute("aria-required", "true");
                }
            });
        });
    }

    /* ---------- Charts ---------- */
    function wrapChartLabel(label) {
        var words = String(label).trim().split(/\s+/);
        if (words.length < 2) return label;
        var lines = [], current = words[0];
        for (var i = 1; i < words.length; i++) {
            if ((current + " " + words[i]).length > 12) {
                lines.push(current);
                current = words[i];
            } else {
                current += " " + words[i];
            }
        }
        lines.push(current);
        return lines.length > 1 ? lines : label;
    }

    function initCharts() {
        if (!window.Chart) return;
        var defaultPalette = ["#2563EB", "#0F766E", "#7C3AED", "#D97706", "#667085"];

        document.querySelectorAll("canvas[data-chart]").forEach(function (canvas) {
            var compactChart = canvas.parentElement && canvas.parentElement.clientWidth > 0 && canvas.parentElement.clientWidth < 420;
            var axisFontSize = compactChart ? 10 : 12;
            var raw = canvas.getAttribute("data-chart-values");
            var rawLabels = canvas.getAttribute("data-chart-labels");
            if (!raw) return;
            var values, labels;
            try { values = JSON.parse(raw); } catch (e) { return; }
            try { labels = JSON.parse(rawLabels || "[]"); } catch (e) { labels = []; }

            var type = canvas.getAttribute("data-chart") || "bar";
            var horizontal = canvas.getAttribute("data-chart-index-axis") === "y";
            var colors = defaultPalette;
            var rawColors = canvas.getAttribute("data-chart-colors");
            if (rawColors) {
                try {
                    var parsed = JSON.parse(rawColors);
                    if (Array.isArray(parsed) && parsed.length) colors = parsed;
                } catch (e) { /* keep default palette */ }
            }

            var backgroundColor;
            if (type === "doughnut") backgroundColor = colors;
            else if (rawColors) backgroundColor = colors;
            else backgroundColor = "#2563EB";

            var scales = type === "doughnut" ? {} : (horizontal ? {
                x: {
                    beginAtZero: true,
                    ticks: { precision: 0, font: { family: "Inter, system-ui, sans-serif", size: 12 } },
                    grid: { color: "#E3E8EF" }
                },
                y: {
                    grid: { display: false },
                    ticks: {
                        font: { family: "Inter, system-ui, sans-serif", size: axisFontSize },
                        autoSkip: false,
                        callback: function (value) { return wrapChartLabel(this.getLabelForValue(value)); }
                    }
                }
            } : {
                y: { beginAtZero: true, ticks: { precision: 0, font: { family: "Inter, system-ui, sans-serif", size: 12 } }, grid: { color: "#E3E8EF" } },
                x: {
                    grid: { display: false },
                    ticks: {
                        font: { family: "Inter, system-ui, sans-serif", size: axisFontSize },
                        minRotation: 0,
                        maxRotation: 0,
                        autoSkip: false,
                        callback: function (value) { return wrapChartLabel(this.getLabelForValue(value)); }
                    }
                }
            });

            new Chart(canvas, {
                type: type,
                data: {
                    labels: labels,
                    datasets: [{
                        data: values,
                        backgroundColor: backgroundColor,
                        borderColor: "#FFFFFF",
                        borderWidth: type === "doughnut" ? 2 : 0,
                        borderRadius: type === "bar" ? 4 : 0
                    }]
                },
                options: {
                    indexAxis: horizontal ? "y" : "x",
                    responsive: true,
                    maintainAspectRatio: false,
                    font: { family: "Inter, system-ui, sans-serif" },
                    plugins: {
                        legend: {
                            display: type === "doughnut",
                            position: "bottom",
                            labels: { boxWidth: 12, boxHeight: 12, font: { family: "Inter, system-ui, sans-serif", size: 12 } }
                        }
                    },
                    scales: scales
                }
            });
        });
    }

    /* ---------- Clock in / out ---------- */
    var attendanceBadgeState = {
        Present: "present",
        Late: "late",
        Absent: "absent",
        HalfDay: "halfday",
        Remote: "remote",
        Holiday: "draft",
        OnLeave: "onleave"
    };
    var attendanceBadgeLabel = {
        Present: "Present",
        Late: "Late",
        Absent: "Absent",
        HalfDay: "Half day",
        Remote: "Remote",
        Holiday: "Holiday",
        OnLeave: "On leave"
    };

    function renderAttendanceBadge(status) {
        var span = document.createElement("span");
        span.className = "badge-status is-" + (attendanceBadgeState[status] || "draft");
        span.textContent = attendanceBadgeLabel[status] || status;
        return span;
    }

    function formatDuration(ms) {
        var total = Math.max(0, Math.floor(ms / 1000));
        var hours = Math.floor(total / 3600);
        var minutes = Math.floor((total % 3600) / 60);
        var seconds = total % 60;
        function pad(n) { return n < 10 ? "0" + n : String(n); }
        return pad(hours) + ":" + pad(minutes) + ":" + pad(seconds);
    }

    function startClockTimer() {
        var timer = document.querySelector("[data-clock-timer]");
        if (!timer) return;
        var inline = timer.hasAttribute("data-clock-timer-inline");
        var startRaw = timer.getAttribute("data-clock-in-utc");
        var endRaw = timer.getAttribute("data-clock-out-utc");
        if (!startRaw) {
            timer.textContent = "—";
            if (inline) timer.classList.add("d-none");
            return;
        }
        var start = new Date(startRaw);
        if (isNaN(start.getTime())) return;

        if (timer._clockInterval) {
            window.clearInterval(timer._clockInterval);
            timer._clockInterval = null;
        }

        if (endRaw) {
            var end = new Date(endRaw);
            var hours = !isNaN(end.getTime()) ? Math.max(0, (end.getTime() - start.getTime()) / 3600000) : 0;
            timer.textContent = hours.toFixed(2) + " h";
            if (inline) timer.classList.add("d-none");
            return;
        }

        if (inline) timer.classList.remove("d-none");
        function tick() {
            var nowRaw = timer.getAttribute("data-now-utc");
            var now = nowRaw ? new Date(nowRaw) : new Date();
            if (isNaN(now.getTime())) now = new Date();
            timer.textContent = (inline ? "· " : "") + formatDuration(now.getTime() - start.getTime());
        }
        tick();
        timer._clockInterval = window.setInterval(tick, 1000);
    }

    function configureClockButton(button, state) {
        if (!button) return;
        setBusy(button, false);
        if (state.canClockIn) {
            button.dataset.clockAction = "ClockIn";
            button.className = "btn btn-primary";
            button.innerHTML = '<i class="bi bi-box-arrow-in-right" aria-hidden="true"></i> Clock in';
        } else if (state.canClockOut) {
            button.dataset.clockAction = "ClockOut";
            button.className = "btn btn-success";
            button.innerHTML = '<i class="bi bi-box-arrow-right" aria-hidden="true"></i> Clock out';
        } else {
            var done = document.createElement("span");
            done.className = "badge-soft";
            done.innerHTML = '<i class="bi bi-check2-circle" aria-hidden="true"></i> Day complete';
            button.parentElement.replaceChild(done, button);
        }
    }

    function applyClockState(data, button) {
        var clockIn = document.querySelector("[data-clock-in]");
        var clockOut = document.querySelector("[data-clock-out]");
        var status = document.querySelector("[data-clock-status]");
        if (clockIn) clockIn.textContent = data.clockInDisplay || "—";
        if (clockOut) clockOut.textContent = data.clockOutDisplay || "—";
        if (status) {
            status.textContent = "";
            if (data.status) status.appendChild(renderAttendanceBadge(data.status));
            else status.textContent = "Not started";
        }
        var timer = document.querySelector("[data-clock-timer]");
        if (timer) {
            if (data.clockInUtc) timer.setAttribute("data-clock-in-utc", data.clockInUtc);
            if (data.clockOutUtc) timer.setAttribute("data-clock-out-utc", data.clockOutUtc);
            else timer.removeAttribute("data-clock-out-utc");
            startClockTimer();
        }
        configureClockButton(button, data);
    }

    function initClock() {
        startClockTimer();

        document.querySelectorAll("[data-clock-action]").forEach(function (button) {
            button.addEventListener("click", function () {
                if (button.disabled) return;
                var action = button.dataset.clockAction;
                if (action !== "ClockIn" && action !== "ClockOut") return;
                setBusy(button, true);

                fetch(baseUrl() + "Attendance/" + action, {
                    method: "POST",
                    headers: {
                        "RequestVerificationToken": csrfToken(),
                        "X-Requested-With": "XMLHttpRequest",
                        "Accept": "application/json"
                    }
                }).then(function (response) {
                    return response.json().catch(function () {
                        return { success: response.ok, message: response.ok ? "" : "The clock action failed." };
                    });
                }).then(function (data) {
                    if (data.success) {
                        applyClockState(data, button);
                        showToast(data.message || (action === "ClockIn" ? "Clocked in." : "Clocked out."), "success");
                    } else {
                        setBusy(button, false);
                        showToast(data.message || "The clock " + (action === "ClockIn" ? "in" : "out") + " could not be recorded. Try again.", "error");
                    }
                }).catch(function () {
                    setBusy(button, false);
                    showToast("Could not reach the server to record your clock " + (action === "ClockIn" ? "in" : "out") + ". Check your connection and try again.", "error");
                });
            });
        });
    }

    /* ---------- Password visibility + caps lock ---------- */
    function initPasswordFields() {
        document.querySelectorAll("[data-password-toggle]").forEach(function (button) {
            var target = document.getElementById(button.getAttribute("data-target") || "");
            if (!target) return;
            button.addEventListener("click", function () {
                var show = target.type === "password";
                target.type = show ? "text" : "password";
                button.setAttribute("aria-pressed", show ? "true" : "false");
                button.setAttribute("aria-label", show ? "Hide password" : "Show password");
                var icon = button.querySelector("i");
                if (icon) icon.className = "bi " + (show ? "bi-eye-slash" : "bi-eye");
            });
        });

        document.querySelectorAll(".password-field").forEach(function (wrapper) {
            var hint = wrapper.querySelector("[data-caps-hint]")
                || (wrapper.parentElement && wrapper.parentElement.querySelector("[data-caps-hint]"));
            if (!hint) return;
            var input = wrapper.querySelector("input");
            if (!input) return;

            function update(e) {
                var on = false;
                try {
                    on = e.getModifierState && !!(e.getModifierState("CapsLock") || e.getModifierState("Capslock"));
                } catch (err) { on = false; }
                hint.hidden = !on;
            }
            input.addEventListener("keydown", update);
            input.addEventListener("keyup", update);
            input.addEventListener("blur", function () { hint.hidden = true; });
        });
    }

    /* ---------- Leave request preview ---------- */
    function initLeavePreview() {
        var form = document.querySelector("form[data-leave-form]");
        if (!form) return;
        var preview = form.querySelector("[data-leave-preview]");
        if (!preview) return;

        var typeInput = form.querySelector('[name="LeaveTypeId"]');
        var startInput = form.querySelector('[name="StartDate"]');
        var endInput = form.querySelector('[name="EndDate"]');
        var halfInput = form.querySelector('[name="IsHalfDay"]');
        var portionInput = form.querySelector('[name="DayPortion"]');
        var sessionInput = form.querySelector('[name="DaySession"]');

        function chosenPortion() {
            if (portionInput) return portionInput.value || "FullDay";
            return halfInput && halfInput.checked ? "HalfDay" : "FullDay";
        }

        function isPartialDay() {
            return chosenPortion() !== "FullDay" || !!(halfInput && halfInput.checked);
        }

        function portionLabel(portion) {
            switch (portion) {
                case "ThreeQuarterDay": return "three-quarter day";
                case "HalfDay": return "half day";
                case "QuarterDay": return "quarter day";
                default: return "";
            }
        }

        var minDate = form.getAttribute("data-min-date");
        if (minDate && startInput && !startInput.min) startInput.min = minDate;

        function updateDateBounds() {
            if (!startInput || !endInput) return;
            if (startInput.value) endInput.min = startInput.value;
            if (isPartialDay() && startInput.value) endInput.value = startInput.value;
        }

        function setPreview(kind, content) {
            preview.className = "leave-preview" + (kind === "warning" ? " is-warning" : kind === "error" ? " is-error" : "");
            preview.textContent = "";
            content.forEach(function (node) { preview.appendChild(node); });
        }

        function textEl(tag, className, text) {
            var el = document.createElement(tag);
            if (className) el.className = className;
            if (text !== undefined) el.textContent = text;
            return el;
        }

        function showNeutral(message) {
            setPreview("neutral", [textEl("span", "", message)]);
        }

        var timer = null;
        var controller = null;

        function requestPreview() {
            updateDateBounds();
            if (!typeInput || !startInput || !endInput || !typeInput.value || !startInput.value || !endInput.value) {
                showNeutral("Select a leave type and dates to see the working-day count.");
                return;
            }
            if (endInput.value < startInput.value) {
                setPreview("error", [textEl("span", "", "The end date cannot be before the start date.")]);
                return;
            }

            if (controller) controller.abort();
            controller = new AbortController();

            var params = new URLSearchParams({
                leaveTypeId: typeInput.value,
                startDate: startInput.value,
                endDate: endInput.value,
                dayPortion: chosenPortion(),
                daySession: sessionInput ? sessionInput.value || "None" : "None"
            });

            fetch(baseUrl() + "Leave/Preview?" + params.toString(), {
                headers: { "Accept": "application/json" },
                signal: controller.signal
            }).then(function (response) {
                if (!response.ok) throw new Error("preview failed");
                return response.json();
            }).then(function (data) {
                if (!data.ok) {
                    setPreview("error", [textEl("span", "", data.error || "These dates cannot be requested.")]);
                    return;
                }
                var portionText = portionLabel(data.dayPortion);
                var sessionText = data.daySession && data.daySession !== "None" ? " · " + data.daySession.toLowerCase() : "";
                var nodes = [
                    textEl("div", "small text-muted", data.leaveTypeName + (portionText ? " · " + portionText : "") + sessionText),
                    textEl("div", "leave-preview__value", data.totalDays + " working day" + (data.totalDays === 1 ? "" : "s"))
                ];
                if (data.balanceWarning) {
                    setPreview("warning", nodes.concat([textEl("div", "small mt-1", data.balanceWarning)]));
                } else if (typeof data.remaining === "number") {
                    nodes.push(textEl("div", "small text-muted mt-1", data.remaining + " day(s) remaining after this request."));
                    setPreview("neutral", nodes);
                } else {
                    setPreview("neutral", nodes);
                }
            }).catch(function (error) {
                if (error && error.name === "AbortError") return;
                showNeutral("Working-day preview is unavailable. The server will validate your dates on submit.");
            });
        }

        function schedule() {
            window.clearTimeout(timer);
            timer = window.setTimeout(requestPreview, 250);
        }

        [typeInput, startInput, endInput, portionInput, sessionInput, halfInput].forEach(function (el) {
            if (!el) return;
            el.addEventListener("change", function () {
                if (el === startInput || el === halfInput || el === portionInput) updateDateBounds();
                schedule();
            });
        });
        if (startInput && endInput) {
            startInput.addEventListener("input", function () {
                updateDateBounds();
                schedule();
            });
            endInput.addEventListener("input", schedule);
        }
        if (portionInput) {
            // Keep legacy checkbox and new select loosely in sync when both exist.
            portionInput.addEventListener("change", updateDateBounds);
        }
        if (halfInput) {
            halfInput.addEventListener("change", function () {
                if (halfInput.checked && startInput && endInput && startInput.value) endInput.value = startInput.value;
            });
        }
        if (form.getAttribute("data-initial-preview") === "true") requestPreview();
        else showNeutral("Select a leave type and dates to see the working-day count.");
    }

    /* ---------- Realtime notifications (SignalR) ---------- */
    function initRealtimeNotifications() {
        var meta = document.querySelector('meta[name="notifications-hub"]');
        if (!meta || !window.signalR || typeof window.signalR.HubConnectionBuilder !== "function") return;

        var connection = new window.signalR.HubConnectionBuilder()
            .withUrl(meta.getAttribute("content"))
            .withAutomaticReconnect()
            .build();

        connection.on("notification", function (payload) {
            if (!payload) return;
            showToast(payload.title ? payload.title + (payload.message ? " — " + payload.message : "") : payload.message, "success");

            var bell = document.querySelector("[data-notification-bell]");
            if (!bell) return;
            var count = bell.querySelector(".topbar__count");
            var current = count ? parseInt(count.textContent.replace("+", ""), 10) || 0 : 0;
            var next = current + 1;
            if (!count) {
                count = document.createElement("span");
                count.className = "topbar__count";
                count.setAttribute("aria-hidden", "true");
                bell.appendChild(count);
            }
            count.textContent = next > 99 ? "99+" : String(next);
            bell.setAttribute("aria-label", "Notifications, " + next + " unread");
        });

        connection.start().then(function () {
            window.Emplyo = window.Emplyo || {};
            window.Emplyo.realtimeConnected = true;
        }).catch(function () {
            // Realtime is an enhancement; the page still works with full reloads.
        });
    }

    /* ---------- Notifications ---------- */
    function initNotifications() {
        var list = document.querySelector(".notif-list");
        if (!list) return;

        // Preserve scroll position when marking a notification read reloads the list.
        try {
            var saved = sessionStorage.getItem("emplyo-notif-scroll");
            if (saved) {
                sessionStorage.removeItem("emplyo-notif-scroll");
                var parsed = JSON.parse(saved);
                if (parsed && parsed.path === window.location.pathname) {
                    window.requestAnimationFrame(function () { window.scrollTo(0, parsed.y || 0); });
                }
            }
        } catch (e) { /* storage unavailable */ }

        list.addEventListener("submit", function (e) {
            var form = e.target;
            if (!(form instanceof HTMLFormElement)) return;
            try {
                sessionStorage.setItem("emplyo-notif-scroll", JSON.stringify({ path: window.location.pathname, y: window.scrollY }));
            } catch (err) { /* storage unavailable */ }
        });

        list.querySelectorAll("[data-notif-row]").forEach(function (row) {
            row.addEventListener("click", function (e) {
                if (e.target.closest("a, button, input, textarea, select, form, label")) return;
                var form = row.querySelector("form[data-notif-open]") || row.querySelector("form");
                if (form) form.requestSubmit();
            });
        });
    }

    /* ---------- Global search ---------- */
    function initGlobalSearch() {
        var dialog = document.getElementById("global-search");
        var input = document.getElementById("global-search-input");
        var results = document.getElementById("global-search-results");
        var status = document.getElementById("global-search-status");
        if (!dialog || !input || !results) return;

        var triggers = document.querySelectorAll("[data-search-open]");
        var debounceTimer = null;
        var controller = null;
        var options = [];
        var activeIndex = -1;
        var requestId = 0;
        var lastQuery = "";

        function open() {
            if (controller) controller.abort();
            window.clearTimeout(debounceTimer);
            lastQuery = "";
            input.value = "";
            clearResults();
            setStatus("Type to search pages, people and leave.");
            if (typeof dialog.showModal === "function") {
                if (!dialog.open) dialog.showModal();
            } else {
                dialog.setAttribute("open", "");
            }
            window.setTimeout(function () { input.focus(); input.select(); }, 0);
        }

        function close() {
            if (typeof dialog.close === "function") dialog.close();
            else dialog.removeAttribute("open");
        }

        function setStatus(message) {
            if (status) status.textContent = message || "";
        }

        function setExpanded(expanded) {
            input.setAttribute("aria-expanded", expanded ? "true" : "false");
        }

        function clearResults() {
            results.textContent = "";
            options = [];
            activeIndex = -1;
            input.removeAttribute("aria-activedescendant");
            setExpanded(false);
        }

        function setActive(index) {
            if (!options.length) return;
            if (index < 0) index = options.length - 1;
            if (index >= options.length) index = 0;
            activeIndex = index;
            options.forEach(function (el, i) {
                el.setAttribute("aria-selected", i === activeIndex ? "true" : "false");
            });
            input.setAttribute("aria-activedescendant", options[activeIndex].id);
            options[activeIndex].scrollIntoView({ block: "nearest" });
        }

        function navigate(url) {
            if (!url) return;
            close();
            window.location.href = url;
        }

        function render(items, query) {
            clearResults();
            if (!items.length) {
                var empty = document.createElement("li");
                empty.className = "search-results__empty";
                empty.setAttribute("role", "presentation");
                empty.textContent = "No results for \u201c" + query + "\u201d.";
                results.appendChild(empty);
                setStatus("No results found.");
                return;
            }

            var currentGroup = null;
            items.forEach(function (item, index) {
                if (item.group !== currentGroup) {
                    currentGroup = item.group;
                    var heading = document.createElement("li");
                    heading.className = "search-results__group";
                    heading.setAttribute("role", "presentation");
                    heading.textContent = currentGroup;
                    results.appendChild(heading);
                }

                var option = document.createElement("li");
                option.className = "search-results__option";
                option.id = "search-option-" + index;
                option.setAttribute("role", "option");
                option.setAttribute("aria-selected", "false");
                option.dataset.url = item.url;

                var icon = document.createElement("i");
                icon.className = "bi " + (item.icon || "bi-link-45deg");
                icon.setAttribute("aria-hidden", "true");

                var body = document.createElement("div");
                var title = document.createElement("div");
                title.textContent = item.title;
                body.appendChild(title);
                if (item.subtitle) {
                    var subtitle = document.createElement("small");
                    subtitle.textContent = item.subtitle;
                    body.appendChild(subtitle);
                }

                option.appendChild(icon);
                option.appendChild(body);
                option.addEventListener("click", function () { navigate(item.url); });
                option.addEventListener("mousemove", function () {
                    var idx = options.indexOf(option);
                    if (idx !== -1 && idx !== activeIndex) setActive(idx);
                });
                results.appendChild(option);
                options.push(option);
            });

            setExpanded(true);
            setStatus(items.length + " result" + (items.length === 1 ? "" : "s") + ".");
        }

        function search(query) {
            var trimmed = query.trim();
            if (trimmed === lastQuery) return;
            lastQuery = trimmed;

            if (controller) controller.abort();
            controller = new AbortController();
            var id = ++requestId;

            if (!trimmed) {
                clearResults();
                setStatus("Type to search pages, people and leave.");
                return;
            }

            setStatus("Searching\u2026");
            fetch(baseUrl() + "Search?q=" + encodeURIComponent(trimmed), {
                headers: { "Accept": "application/json" },
                signal: controller.signal
            }).then(function (response) {
                if (!response.ok) throw new Error("search failed");
                return response.json();
            }).then(function (data) {
                if (id !== requestId) return;
                render(Array.isArray(data.items) ? data.items : [], trimmed);
            }).catch(function (error) {
                if (error && error.name === "AbortError") return;
                if (id !== requestId) return;
                clearResults();
                setStatus("Search is unavailable right now. Try again.");
            });
        }

        triggers.forEach(function (trigger) {
            trigger.addEventListener("click", open);
        });

        document.addEventListener("keydown", function (e) {
            if (e.key === "Escape" && dialog.open) {
                e.preventDefault();
                close();
                return;
            }
            if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === "k") {
                e.preventDefault();
                if (dialog.open) close(); else open();
            }
        });

        input.addEventListener("input", function () {
            window.clearTimeout(debounceTimer);
            debounceTimer = window.setTimeout(function () { search(input.value); }, 220);
        });

        input.addEventListener("keydown", function (e) {
            if (e.key === "ArrowDown") {
                e.preventDefault();
                setActive(activeIndex + 1);
            } else if (e.key === "ArrowUp") {
                e.preventDefault();
                setActive(activeIndex - 1);
            } else if (e.key === "Enter") {
                if (activeIndex >= 0 && options[activeIndex]) {
                    e.preventDefault();
                    navigate(options[activeIndex].dataset.url);
                } else if (options.length === 1) {
                    e.preventDefault();
                    navigate(options[0].dataset.url);
                }
            }
        });

        dialog.addEventListener("click", function (e) {
            if (e.target !== dialog) return;
            var rect = dialog.getBoundingClientRect();
            var outside = e.clientX < rect.left || e.clientX > rect.right
                || e.clientY < rect.top || e.clientY > rect.bottom;
            if (outside) close();
        });

        dialog.addEventListener("close", function () {
            // A reopen can happen before the queued close event is dispatched.
            if (dialog.open) return;
            if (controller) controller.abort();
            window.clearTimeout(debounceTimer);
            lastQuery = "";
            clearResults();
            setStatus("Type to search pages, people and leave.");
        });

        setStatus("Type to search pages, people and leave.");
    }

    /* ---------- Table scroll affordance ---------- */
    function initTableWraps() {
        var stackedViewport = window.matchMedia("(max-width: 768px)");
        function sync() {
            document.querySelectorAll(".table-wrap").forEach(function (wrap) {
                if (wrap.querySelector(".data-table--stack") && stackedViewport.matches) {
                    wrap.removeAttribute("tabindex");
                    wrap.removeAttribute("role");
                    wrap.removeAttribute("aria-label");
                    return;
                }
                // Keep every desktop table wrapper keyboard-focusable: whether a
                // table overflows depends on font metrics and container width, and
                // axe/layout can change after DOMContentLoaded. A focusable region
                // is always safe and lets keyboard users scroll wide tables.
                wrap.setAttribute("tabindex", "0");
                wrap.setAttribute("role", "region");
                if (!wrap.getAttribute("aria-label")) {
                    var heading = wrap.closest(".card") && wrap.closest(".card").querySelector("h3, h2");
                    wrap.setAttribute("aria-label", (heading ? heading.textContent.trim() : "Data table") + " (scroll horizontally if needed)");
                }
            });
        }
        sync();
        window.addEventListener("load", sync);
        window.addEventListener("resize", function () {
            window.clearTimeout(initTableWraps._timer);
            initTableWraps._timer = window.setTimeout(sync, 150);
        });
        if (stackedViewport.addEventListener) stackedViewport.addEventListener("change", sync);
        if (typeof ResizeObserver === "function") {
            var observer = new ResizeObserver(sync);
            document.querySelectorAll(".table-wrap").forEach(function (wrap) { observer.observe(wrap); });
        }
    }

    ready(function () {
        initSidebar();
        initConfirmDialog();
        initDirtyGuards();
        initValidationAccessibility();
        initCharts();
        initClock();
        initPasswordFields();
        initLeavePreview();
        initNotifications();
        initRealtimeNotifications();
        initGlobalSearch();
        initTableWraps();

        document.querySelectorAll("[data-history-back]").forEach(function (btn) {
            btn.addEventListener("click", function () {
                if (window.history.length > 1) window.history.back();
                else window.location.href = baseUrl();
            });
        });

        document.querySelectorAll("[data-reload]").forEach(function (btn) {
            btn.addEventListener("click", function () { window.location.reload(); });
        });

        document.querySelectorAll(".toast-item").forEach(function (item) {
            var isError = item.classList.contains("error");
            var timeout = isError ? 0 : parseInt(item.getAttribute("data-timeout") || "8000", 10);
            initToastItem(item, timeout);
        });

        document.querySelectorAll("[data-auto-submit]").forEach(function (el) {
            el.addEventListener("change", function () {
                var form = el.closest("form");
                if (form) form.requestSubmit ? form.requestSubmit() : form.submit();
            });
        });

        // Expose for inline page scripts and tests.
        window.Emplyo = window.Emplyo || {};
        window.Emplyo.showToast = showToast;
    });
})();
