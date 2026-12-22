# SuperAssist IME · Open-source Chinese keyboard for Android and Windows

SuperAssist IME is a Chinese Pinyin keyboard for people who manage multiple Android phones, answer overseas buyers and reuse product files. Its Android keyboard combines a shared clipboard, a synced media library, Chinese–English translation and pronunciation practice.

[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [Release notes](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/tag/windows-1.6.3) · [Windows SHA-256](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/windows-1.6.3/SHA256SUMS.txt) · [Android SHA-256](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/1.2.2/SHA256SUMS.txt)

| Download | Requirements | Included |
| --- | --- | --- |
| [Android 1.2.2 APK](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/1.2.2/SuperAssist-IME-1.2.2-arm64-v8a.apk) | Android 9+, ARM64 | Nine-key and QWERTY Pinyin, voice input, next-line suggestions, clipboard, library, translation and English pronunciation |
| [Windows 1.6.3 installer](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/windows-1.6.3/SuperAssist-IME-1.6.3-windows-x64.exe) | Windows 10/11 x64, Simplified Chinese language installed | Pinyin for 32/64-bit apps, personal learning, clipboard sync, library, translation, live dictation and offline mouse handwriting |

The Android package is listed in the [Android SHA-256 manifest](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/1.2.2/SHA256SUMS.txt). Open Notes on the Windows toolbar to paste screenshots, insert pictures or play MP4 clips in the document. Android 1.2.2 opens notes from the library. Sync both the note and its attachments before switching devices. Reminders run on the device that created them.

The public Windows installer is unsigned. Check its SHA-256 before installing. Use the Start menu to open the separate desktop companion. It supports [paired clipboard sync](windows/companion/Clipboard/README.md), [a media library and PDF page export](windows/companion/Library/README.md), offline Chinese–English draft translation, live dictation and offline mouse handwriting. Local text pairing supports up to 16 phones. Direct LAN file transfer requires separate pairing with one phone using the same Baidu account. Network features require configuration. Translation sends a draft only on request. Voice correction is a separate opt-in for the current session. When enabled, it sends the transcript after each recording to your chosen service and may incur charges. Read the [test scope](docs/superassist-releases/windows-1.6.3.md) before upgrading. The following workflows run on Android.

## Copy on one Android phone and share on another

Enable text and attachment sync separately. On a configured local network, phones can transfer images, videos and files up to 100 MB directly. Use a configured cloud drive across networks. Save frequently used product photos, videos, documents and replies in the synced library. Check that the receiving app accepts the file and verify the recipient before sending.

## Share one page of a PDF catalog

Open the PDF in the library, find the relevant page and hold it for about three seconds. The keyboard prepares a PNG image of that page. The original PDF stays in the library.

## Translate a sales message and practice English

With the local model installed, preview English while typing Chinese. Drafts written mostly in English can be translated into Chinese. Use pronunciation hints and text-to-speech to practice phrases such as “shipping excluded”. Optional AI proofreading sends drafts to your configured provider after a pause and may incur charges. Check negation, currency, dates and quantities before sending a quote.

## Build and audit

[Android build](docs/SUPERASSIST-BUILD.md) · [Windows build](windows/README.md) · [Licenses and credits](docs/SUPERASSIST-THIRD-PARTY.md) · [GPL v3](LICENSE) · [Report a bug](https://github.com/ganyaqi888-crypto/SuperAssist-IME/issues)

Select **译** on the floating bar for offline Chinese–English translation or an optional multilingual AI review. Use **更多 → 自定义工具栏** to choose tools and reorder them. AI review may make up to three billable requests. Check all prices, terms and deadlines before sending.
