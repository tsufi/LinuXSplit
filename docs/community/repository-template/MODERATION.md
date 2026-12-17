# Review and moderation

Reviewers check every submission before merging:
- **Validation passes** (CI), and the package installs in LinuXSplit.
- **Licence:** every entry states one (SPDX preferred). Everything in the package may be redistributed:
  - reference images are small crops;
  - no paid assets;
  - fonts under OFL or similar, with their licence file;
  - attribution where required.
- **Declarative content only:** no executables, no obfuscated theme code, no remote resources in themes (the sandbox
  blocks them anyway).
- **No tracking and no personal data:** no user names, paths, capture device IDs or recordings.
- **Accurate metadata:** game, category, setup, capture methods and compatibility.
- **Updates:** from the original author, or with their permission. Forks get a new `id` and name.
- **Removal:** content is removed for licence problems, misleading metadata, malicious behaviour or abuse. Reports go
  through the entry's `issues` link or the repository's issues.
- **Trust:** an index is trusted as a whole: whoever controls it controls its checksums. Keep maintainer access small,
  and require reviews for merges. Signed indexes are future work.
