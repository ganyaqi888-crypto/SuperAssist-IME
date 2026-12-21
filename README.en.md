# SuperAssist IME · Open-source Chinese keyboard for Android and Windows

SuperAssist IME is a Chinese Pinyin keyboard for people who manage multiple Android phones, answer overseas buyers and reuse product files. Its Android keyboard combines a shared clipboard, a synced media library, Chinese–English translation and pronunciation practice.

[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [Release notes](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/tag/v1.2.0) · [SHA-256 checksums](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SHA256SUMS.txt)

| Download 1.2.0 | Requirements | Included |
| --- | --- | --- |
| [Android APK](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SuperAssist-IME-1.2.0-arm64-v8a.apk) | Android 9+, ARM64 | Nine-key and QWERTY Pinyin, voice input, next-line suggestions, clipboard, library, translation and English pronunciation |
| [Windows installer](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SuperAssist-IME-1.2.0-windows-x64.exe) | Windows 10/11 x64, Simplified Chinese language installed | Offline Pinyin and local learning for 32-bit and 64-bit apps |

The public Windows installer is unsigned. Check its SHA-256 before installing. It does not include the desktop sync service, library or translation UI. The following workflows run on Android.

## Copy on one Android phone and share on another

Enable text and attachment sync separately. On a configured local network, phones can transfer images, videos and files up to 100 MB directly. Use a configured cloud drive across networks. Save frequently used product photos, videos, documents and replies in the synced library. Check that the receiving app accepts the file and verify the recipient before sending.

## Share one page of a PDF catalog

Open the PDF in the library, find the relevant page and hold it for about three seconds. The keyboard prepares a PNG image of that page. The original PDF stays in the library.

## Translate a sales message and practice English

With the local model installed, preview English while typing Chinese. Drafts written mostly in English can be translated into Chinese. Use pronunciation hints and text-to-speech to practice phrases such as “shipping excluded”. Optional AI proofreading sends drafts to your configured provider after a pause and may incur charges. Check negation, currency, dates and quantities before sending a quote.

## Build and audit

[Android build](docs/SUPERASSIST-BUILD.md) · [Windows build](windows/README.md) · [Licenses and credits](docs/SUPERASSIST-THIRD-PARTY.md) · [GPL v3](LICENSE) · [Report a bug](https://github.com/ganyaqi888-crypto/SuperAssist-IME/issues)
