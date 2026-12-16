---
id: L04
title: A step needs the owner's desktop (windows, screenshots, a browser)
status: open
applies: before-go
---
**Stops the run:** a visual check would open windows on the owner's screen, which is not allowed, or company policy blocks the headless browser.

**Seen:** Emerging Risk U9, the prototype walk needed the demo app's windows. Newsfeed, the browser refused headless control, so the screenshot script could not run.

**Check before Go:** every visual check runs off-screen: the app has a headless picture mode, the screenshot script runs once.

**Prevention:** build the off-screen mode before the run; otherwise move visual checks to the owner's list.
