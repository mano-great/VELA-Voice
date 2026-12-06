# Vela Voice Business 2.1

Extract the Windows x64 archive and open **VelaVoice.exe**. Quit the previous version first if it is still open.

1. Paste your NVIDIA key in **Settings**. The key must have access to the hosted speech endpoints and Nemotron 3 Ultra.
2. In **Conversation**, choose **Start recording**. Captions appear while you talk. The default uses NVIDIA Parakeet and auto-detects among its supported languages. For a broader range of languages, check **Wider language coverage** before starting. That mode sends short sections to NVIDIA-hosted Whisper Large v3 and captions appear every few seconds as results arrive.
3. Open **Notes** or **Summary** whenever you like. Nemotron starts after the first confirmed transcript and refreshes periodically as new captions are confirmed. It prepares a final version after you stop.
4. In **Conversation**, use **Ask Nemotron 3 Ultra** to ask about the transcript so far or chat directly before recording. Questions and answers stay with that conversation. Use **Import audio** for an existing recording.

Get everyone’s permission before recording. Recorded audio goes to NVIDIA for speech recognition. Transcript text and any questions go to NVIDIA for analysis. Windows encrypts the API key for the current account, and Vela saves transcript history under **Local AppData → VelaVoice → Conversations**. If the connection drops, **Retry transcription** sends the saved audio to NVIDIA again. Successful transcription removes the temporary audio copy.

The app captures the Windows default microphone. You can import recordings from another system. Models support different languages and may struggle with noise, overlapping speakers, or frequent language changes. Check important decisions and action items against the source timestamps.

See [README.md](README.md) for source builds and service references.
