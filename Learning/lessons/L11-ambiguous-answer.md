---
id: L11
title: An ambiguous owner answer is read as the risky option
status: open
applies: running
---
**Went wrong:** asked "commit the template (A) or keep it out (B)", the owner wrote "no commit it". The orchestrator read A, said "tell me now if you meant B", and went straight on to merge without waiting. Licensed material reached the main branch.

**Seen:** Emerging Risk stage 3. Also "I accept" and "Go" read as accepting a recommendation (harmless those times).

**Prevention:** when an answer fits more than one option and one of them is irreversible, licensed, costly or outward-facing, ask again with the options and do not go on until answered. Saying "tell me if you meant otherwise" is not waiting.
