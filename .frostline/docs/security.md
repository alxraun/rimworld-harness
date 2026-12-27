# RWH security policy authoring

## Audience

- Write [SECURITY.md](../../SECURITY.md) for people deciding whether to run a project or report a vulnerability.
- Assume no knowledge of RWH internals.
- Keep a fact only if it changes what readers trust, what they share or how they report a problem.

## Structure

- Open with the release lines that receive security fixes.
- Put the private reporting link first in the reporting section. If it fails, explain how to request private contact without disclosing details.
- List the minimum evidence needed to reproduce and assess a report. Tell readers what to redact or withhold.
- Group risks by trust boundary. Make clear which processes run with the user's permissions and which run inside the sandbox.

## Style

- Use the same structure for parallel sections. Start both host and game sections with a one-sentence summary, then use bullets with bold topic labels. State each risk once, beside the affected resource or action.
- Name who can read, change or control what. State limits on protection explicitly.
- Give one recommendation for a shared risk. Omit tool-specific checklists, command recipes and lists of credential files.
- Leave internal paths, queue limits and cleanup schedules to technical references.

| Prefer | Omit |
|---|---|
| The game can read hook output. | The sequence of log writes. |
| Session messages are stored in plaintext. | Queue sizes and retention mechanics. |

## Maintenance

- Review supported release lines and the reporting link before each release. Change the support statement only when support changes.
- Recheck affected claims when permissions, data exposure or sandbox behavior changes. Verify platform-specific claims against the relevant implementation and tests.
- Replace outdated guidance in place. Keep release history in CHANGELOG.md.
