"use strict";
const time = document.getElementById("time");
LinuXSplit.onFrame(now => { time.textContent = LinuXSplit.formatTimer(now.timeMs, 2); });
