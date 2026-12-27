# Local model discovery

The Local page reads the catalogs of already-running inference services. The detector
does **not** search the disk, execute binaries, start a model, download weights,
scan a range of ports, ask for a cloud key, or require access to a project.
Zed's [local model guide](https://zed.dev/docs/ai/use-a-local-model) and
[LM Studio provider](https://github.com/zed-industries/zed/blob/main/crates/language_models/src/provider/lmstudio.rs)
illustrate this catalog-based pattern; this is an independent implementation.

| Runtime | Loopback port | Catalog | What the status means |
| --- | --- | --- | --- |
| [Ollama](https://docs.ollama.com/api/tags) | 11434 | `/api/tags`, [`/api/ps`](https://docs.ollama.com/api/ps) | Installed IDs and separately which are loaded. Cloud aliases and non-completion models are filtered when identified by the runtime. Older runtimes can omit capabilities. |
| [LM Studio](https://lmstudio.ai/docs/developer/rest/list) | 1234 | `/api/v1/models` or [legacy v0](https://lmstudio.ai/docs/developer/rest/endpoints) | Local chat models; loaded instance aliases are returned intact. Embedding and decision models are not chat providers. |
| [llama.cpp](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md) | 8080 | `/v1/models` | Llama server's advertised model IDs. If a server does not report residency, status is unknown, not “loaded”. |

Discovery never sends an Authorization header, cookies or settings from another provider.
Requests go directly to literal IPv4 loopback; proxies and redirects are disabled.
Each service has an independent two-second deadline; a missing server does not hide the rest.
The catalog size limit is 1 MiB per response, 128 IDs per service. A protected catalog is
reported as requiring authentication. Custom ports and raw GGUF files without an inference
server aren't automatically discovered. A model reported by the runtime is not a guarantee
that it fits the user's GPU or supports tools.

Selecting a discovered ID uses the ordinary model profile. Models not yet in memory can load
on first inference according to the user's Ollama/LM Studio configuration. Discovery itself
never starts inference. Refresh fetches a new catalog instead of reusing stale entries.

## Developer check

The cross-platform `ci/acceptance/ProviderSmoke` suite covers statuses, exact chat IDs,
duplicate/remote/non-chat filtering, auth isolation, invalid and oversized replies, and refresh.
With an already running local runtime, run
`dotnet run -c Release --project ci/acceptance/ProviderSmoke -- local-installed <served-model-id>`
to assert the model is found through the same production discovery entry point without sending a prompt.
