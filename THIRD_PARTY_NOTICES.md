# Third-Party Notices

VoxClick is licensed under the [MIT License](LICENSE). It builds on the following open-source packages, runtimes, and optional downloadable models.

## Python Dependencies (`pyproject.toml`)

- **MCP & Web / Async**: `mcp` (MIT), `httpx` (BSD-3-Clause), `httpx-sse` (MIT), `anyio` (MIT), `starlette` (BSD-3-Clause), `sse-starlette` (BSD-3-Clause), `uvicorn` (BSD-3-Clause), `websockets` (BSD-3-Clause), `python-socks` (Apache-2.0), `h11` (MIT), `httpcore` (BSD-3-Clause), `certifi` (MPL-2.0), `idna` (BSD-3-Clause).
- **Validation & Data**: `pydantic`, `pydantic-core`, `pydantic-settings`, `annotated-types`, `typing-extensions`, `typing-inspection` (MIT), `attrs` (MIT), `jsonschema`, `jsonschema-specifications`, `referencing`, `rpds-py` (MIT), `msgpack` (Apache-2.0).
- **Security & CLI**: `cryptography` (Apache-2.0 / BSD-3-Clause), `pyjwt` (MIT), `cffi` (MIT), `pycparser` (BSD-3-Clause), `click` (BSD-3-Clause), `python-dotenv` (BSD-3-Clause), `python-multipart` (Apache-2.0).
- **Screen & Imaging**: `pillow` (MIT-CMU / HPND), `mss` (MIT).
- **macOS Optional Bridges** (`sys_platform == 'darwin'`): `pyobjc-core` and `pyobjc-framework-*` (MIT).
- **Optional Voice & Local STT** (`[voice]`, `[local-stt]`): `sounddevice` (MIT), `onnx-asr` (MIT), `onnxruntime` (MIT), `numpy` (BSD-3-Clause), `flatbuffers` (Apache-2.0), `protobuf` (BSD-3-Clause), `sympy` (BSD-3-Clause), `mpmath` (BSD-3-Clause), `coloredlogs` (MIT), `humanfriendly` (MIT), `packaging` (Apache-2.0 / BSD-2-Clause).
- **Development** (`[dev]`): `pytest`, `iniconfig`, `pluggy` (MIT), `pygments` (BSD-2-Clause), `coverage` (Apache-2.0).

## Rust Dependencies (`clients/Cargo.toml` & `clients/Cargo.lock`)

- `serde`, `serde_json` (MIT OR Apache-2.0)
- `tungstenite` (MIT OR Apache-2.0)
- `regex`, `fancy-regex` (MIT OR Apache-2.0)

## Windows GUI Dependencies (`clients/windows-gui/VoxClick.Windows.csproj`)

- `Microsoft.WindowsAppSDK` & `Microsoft.Windows.SDK.BuildTools` (Microsoft Software License / MIT)
- `System.Speech`, `System.Text.Json`, `System.Drawing.Common`, `System.CommandLine` (MIT)
- `Microsoft.Extensions.Hosting`, `Microsoft.Extensions.Logging`, `Microsoft.Extensions.DependencyInjection` (MIT)
- `KokoroSharp.CPU` (MIT)

## Android Companion (`clients/android/build.gradle.kts`)

- `androidx.core:core-ktx`, `androidx.lifecycle:lifecycle-runtime-ktx`, `androidx.annotation:annotation` (Apache-2.0)

## Optional Downloadable Speech Models

These models are not bundled in the source repository; they are downloaded on demand with SHA-256 verification:

- **NVIDIA Parakeet TDT 0.6B v3 (ONNX int8)** (`istupakov/parakeet-tdt-0.6b-v3-onnx`, `src/voxclick/audio/local_speech.py`): CC-BY-4.0.
- **NVIDIA Canary 180M Flash (ONNX)** (`istupakov/canary-180m-flash-onnx`, `src/voxclick/audio/local_speech.py`): CC-BY-4.0.
- **OpenAI Whisper Small & Large v3 Turbo (ONNX quantized)** (`onnx-community/whisper-small`, `onnx-community/whisper-large-v3-turbo`, `src/voxclick/audio/local_speech.py`): MIT / Apache-2.0.
- **Kokoro TTS (`kokoro.onnx`)** (`Lyrcaxis/KokoroSharpBinaries` v2.0.0, `clients/windows-gui/src/KokoroSpeech.cs`): Apache-2.0.
- **Dexter-1 0.8B** (`SteelmanLabs/Dexter-1-0.8B`, optional external pointer server, not bundled): Apache-2.0.
