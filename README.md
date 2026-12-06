# Vela Voice Business 2.1

Vela Voice is a Windows desktop app that streams microphone audio to NVIDIA, shows live captions, and updates meeting notes and summaries as the conversation progresses.

| Screen | What it does |
| --- | --- |
| **Conversation** | Record from the Windows microphone or import audio. Follow live captions, revisit saved conversations by date and time, and copy timestamped transcripts. |
| **Notes** | Get automatic notes, decisions, and action items as captions are confirmed. Timestamp links jump to the source lines. |
| **Summary** | Read the evolving recap and key takeaways. Nemotron refreshes the recap after recording stops. |
| **Settings** | Save a single NVIDIA API key for speech, notes, summary, and chat. |

**Ask Nemotron 3 Ultra** in Conversation streams answers as they are generated. Ask about the transcript so far or start a chat before recording. Questions and answers are saved with the conversation.

## Run on Windows

Build the portable Windows x64 app using the steps below, then open **VelaVoice.exe** in the release folder. If you already have the portable ZIP, extract the entire archive before opening the app. See [START-HERE.md](START-HERE.md) for the recording workflow.

Default captions stream through [NVIDIA Parakeet Multilingual](https://build.nvidia.com/nvidia/parakeet-1_1b-rnnt-multilingual-asr/api), which detects among its supported languages. Choose **Wider language coverage** before starting to use [NVIDIA-hosted Whisper Large v3](https://build.nvidia.com/openai/whisper-large-v3/api) on short audio windows. Its captions arrive in batches. Supported languages and accuracy vary by model.

Audio and transcript text go to NVIDIA. Vela encrypts the key for the current Windows account and saves conversations locally. A temporary copy of the audio supports recovery after a disconnect. Get everyone’s permission before recording.

## Build from source

Install the .NET 10 SDK and run the following from PowerShell in the repository root.

~~~powershell
.\Build-Release.ps1
~~~

The script publishes a self-contained Windows x64 build in the release folder. An NVIDIA API key with access to the speech and [Nemotron 3 Ultra](https://docs.api.nvidia.com/nim/reference/nvidia-nemotron-3-ultra-550b-a55b-infer) endpoints is required to use the AI features.

## License

The Vela Voice source is available under the [MIT License](LICENSE). NAudio, gRPC, Protocol Buffers, and .NET retain their upstream licenses and notices. The NVIDIA hosted API has separate terms.
