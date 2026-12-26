---
status: accepted (17.0; the rows, the list, peek, send, upload, invoke, create and purge on AWS, and the same without invoke for Azure Storage are implemented, the rest is pending)
---

# Group emulator resources by service and delete only from the dashboard

Date: 2026-12-24

An application can create queues long after the AppHost starts. Show one child per service under the AWS or Azure emulator, with discovered items in its details. This keeps a hundred queues from becoming a hundred dashboard rows. Refresh the [resource inventory](../../GLOSSARY.md#clouds-and-emulators) automatically by default, with bounded concurrency and a manual refresh command. A failed listing must not change emulator health.

Show all resource types that the selected emulator's general listing mechanism can discover, including types without dedicated commands. Where that mechanism lacks coverage, ask priority services on the same emulator directly. For example, ask SQS for queues if the general listing cannot enumerate them. This avoids maintaining a separate integration for every service. Report an empty result only after a successful query. Distinguish unsupported listings from failed requests.

Use Aspire commands and its existing agent integration. Offer only operations verified on the selected backend. An agent inspecting a backlog should be able to peek without consuming a message. It must not be able to empty the queue.

| Operation | Dashboard | CLI and MCP agents |
| --- | --- | --- |
| Health, inventory, describe, bounded reads and peek | Yes | Yes |
| Send, publish, invoke and upload | Yes | Yes |
| Create a queue, a bucket or a container | Yes | Yes |
| Purge, clear and reset | Confirmation required | No |
| Sensitive diagnostic bundle | Yes | No |

Aspire cannot tell the command line from an agent, so both get the same commands. Neither needs a setting that allows writing first.

Verify access at invocation as well as discovery. In Aspire 17.0.0, a command that is visible only in the dashboard is hidden from the command line and from agents, but runs for everyone who knows its name, and without its confirmation. So a command that deletes asks the question itself, and refuses when nobody can answer. A confirmed reset must name the affected instance. Keep implementation helpers out of agent discovery. Do not build a separate MCP server.

Offer a vendor management link only when it opens the intended emulator instance. Explain any login or license requirement. Never link an emulated resource to a real cloud console. An optional local shell requires verified isolation from real cloud profiles and endpoints; use existing terminal and CLI tools.
