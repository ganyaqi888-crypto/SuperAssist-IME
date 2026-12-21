# SuperAssist IME for Windows

This public Windows 10/11 x64 build provides a TSF front end for x86 and x64 clients, an isolated x64 Pinyin backend, local learning and registration tools. It uses a dedicated CLSID, profile and local data path. It does not bundle a desktop synchronization service, recovered settings UI, private profiles or third-party ranking weights.

## Build from a fresh checkout

Use PowerShell 7.3+, Python 3.10+, MinGW-w64 g++ and windres on PATH, Visual Studio 2022 Build Tools with the x86 C++ toolchain and Windows SDK, and Inno Setup 6. Extract [librime 1.18.0 for Windows MSVC x64](https://github.com/rime/librime/releases/tag/1.18.0) and place the unmodified rime.dll beside rime_deployer.exe in a clean tools folder. Both hashes are checked before use.

```powershell
pwsh -NoProfile -File .\windows\Build.ps1 -Runtime C:\tools\rime\dist\bin -Python python
python .\windows\smoke.py
```

Use `-Compiler` to supply a different ISCC.exe location. Build in a fresh checkout for each release. The output is `windows/distribution/SuperAssist-IME-1.2.0-windows-x64.exe`. The script runs the registration state tests and verifies the payload with the installer helper without registering it on the development machine.

## Data provenance

- [Third-party sources](https://github.com/ganyaqi888-crypto/SuperAssist-IME/releases/download/v1.2.0/SuperAssist-Windows-sources.zip) contain librime, its plugins and dependencies. See the [notices](NOTICE.md) and [licenses](licenses/).
- [build_index.py](build_index.py) builds the prism, reverse and table files with the official deployer from the [base dictionary and schemas](data/). The optional extended table is excluded. It also builds a separate spelling index from the same text, checks the reserved codes, and generates its size and digest header before compiling the native code.
- [smoke.py](smoke.py) starts five isolated backend processes. The test checks protocol negotiation and expected candidates for synthetic inputs. It does not validate insertion into real desktop applications, installation on a clean machine or long-term learning quality.
