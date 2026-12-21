#pragma once
// SuperAssist optional cloud-candidate client. Header-only on purpose: it adds no
// payload file next to the input DLL. Everything here runs on a worker thread;
// nothing in this header touches the TSF UI thread or blocks OnKeyDown.
//
// Configuration: %LOCALAPPDATA%\SuperAssist-Windows\cloud-candidates.ini
//   enabled, privacy_consent, endpoint, api_key, model, auto_trigger, hotkey,
//   include_context, max, timeout_ms, mode
// (the remaining UI keys such as daily_limit / cache_ttl_min / hotwords_* are
// ignored here; the cloud service owns them). SUPERASSIST_CLOUD_ROOT overrides the
// directory, SUPERASSIST_CLOUD_PIPE the pipe name. A pipe handle is only ever created
// when enabled=1 && privacy_consent=1 && endpoint and api_key are non-empty.
#include <windows.h>
#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cwchar>
#include <string>
#include <vector>

namespace superassist::recovery::cloud {

inline constexpr wchar_t kDefaultPipe[] = L"\\\\.\\pipe\\SuperAssist.Cloud.1127";
inline constexpr unsigned kDefaultMax = 5;
inline constexpr unsigned kMinMax = 1;
inline constexpr unsigned kMaxMax = 20;
inline constexpr unsigned kDefaultTimeoutMs = 1500;
inline constexpr unsigned kMinTimeoutMs = 200;
inline constexpr unsigned kMaxTimeoutMs = 10000;
// Candidate hygiene limits. The UTF-8 byte limit is checked on the wire bytes
// and the character limit on the decoded UTF-16 text.
inline constexpr size_t kMaxCandidateBytes = 64;
inline constexpr size_t kMaxCandidateChars = 64;
inline constexpr size_t kMaxResponseBytes = 64 * 1024;
inline constexpr size_t kMaxConfigBytes = 256 * 1024;
// Coalescing window before the pipe request; a generation bump cancels.
// Long enough that normal continuous typing does not request every prefix.
inline constexpr unsigned kDebounceMs = 350;

// Built-in manual hotkey. The UI exposes a plain boolean (`hotkey=0|1`,
// default 1): 1 enables Ctrl+Alt+J (the originally documented Ctrl+Alt+OEM_2
// '/' is accepted as a legacy alias too); 0 disables both. Chord strings are
// not part of the configuration format and disable the hotkey.
struct Hotkey {
  bool enabled = true;
};

struct Config {
  bool enabled = false;
  bool privacy_consent = false;
  bool auto_trigger = false;
  bool on_demand = false;
  Hotkey hotkey;
  bool include_context = false;
  std::string endpoint;
  std::string api_key;
  std::string model = "deepseek-chat";
  // "auto" (default), "sentence" or "correct"; auto keeps the legacy
  // five-field CAND request, the other modes append a sixth field.
  std::string mode = "auto";
  unsigned max_candidates = kDefaultMax;
  unsigned timeout_ms = kDefaultTimeoutMs;

  // The ONLY gate for pipe/network activity (and for consuming the hotkey):
  // master switch, explicit privacy consent and a configured service.
  bool usable() const {
    return enabled && privacy_consent && !endpoint.empty() && !api_key.empty();
  }
};

inline std::wstring EnvironmentString(const wchar_t* name) {
  if (!name || !*name) return {};
  const DWORD needed = GetEnvironmentVariableW(name, nullptr, 0);
  if (needed == 0) return {};
  std::wstring value(static_cast<size_t>(needed), L'\0');
  const DWORD got = GetEnvironmentVariableW(name, &value[0], needed);
  if (got == 0 || got >= needed) return {};
  value.resize(got);
  return value;
}

inline std::wstring ConfigDirectory() {
  const std::wstring root = EnvironmentString(L"SUPERASSIST_CLOUD_ROOT");
  if (!root.empty()) return root;
  const std::wstring local = EnvironmentString(L"LOCALAPPDATA");
  if (!local.empty()) return local + L"\\SuperAssist-Windows";
  return L"SuperAssist-Windows";
}

inline std::wstring ConfigPath() { return ConfigDirectory() + L"\\cloud-candidates.ini"; }

inline std::wstring PipeName() {
  const std::wstring name = EnvironmentString(L"SUPERASSIST_CLOUD_PIPE");
  return name.empty() ? std::wstring(kDefaultPipe) : name;
}

inline std::string TrimAscii(const std::string& s) {
  size_t begin = 0;
  size_t end = s.size();
  while (begin < end) {
    const char c = s[begin];
    if (c != ' ' && c != '\t' && c != '\r' && c != '\n' && c != '\f' && c != '\v') break;
    ++begin;
  }
  while (end > begin) {
    const char c = s[end - 1];
    if (c != ' ' && c != '\t' && c != '\r' && c != '\n' && c != '\f' && c != '\v') break;
    --end;
  }
  return s.substr(begin, end - begin);
}

inline bool ParseU64(const std::string& s, uint64_t& out) {
  if (s.empty() || s.size() > 20) return false;
  uint64_t value = 0;
  for (char c : s) {
    if (c < '0' || c > '9') return false;
    const uint64_t digit = static_cast<uint64_t>(c - '0');
    if (value > (UINT64_MAX - digit) / 10u) return false;
    value = value * 10u + digit;
  }
  out = value;
  return true;
}

inline bool ParseUnsigned(const std::string& s, unsigned long& out) {
  if (s.empty() || s.size() > 10) return false;
  unsigned long long value = 0;
  for (char c : s) {
    if (c < '0' || c > '9') return false;
    value = value * 10u + static_cast<unsigned long long>(c - '0');
    if (value > 0xffffffffull) return false;
  }
  out = static_cast<unsigned long>(value);
  return true;
}

inline std::string LowerAscii(std::string s) {
  for (char& c : s) if (c >= 'A' && c <= 'Z') c = static_cast<char>(c - 'A' + 'a');
  return s;
}

// Plain key=value INI reader: UTF-8 BOM, CRLF/LF, '#'/';' comment lines and
// blank lines are accepted; unknown keys and malformed lines are ignored.
// Every key is independent, so a missing or broken value keeps its default.
inline Config ParseConfig(const std::string& bytes) {
  Config config;
  std::string text = bytes;
  if (text.size() >= 3 && static_cast<unsigned char>(text[0]) == 0xef &&
      static_cast<unsigned char>(text[1]) == 0xbb && static_cast<unsigned char>(text[2]) == 0xbf)
    text.erase(0, 3);
  size_t position = 0;
  while (position <= text.size()) {
    const size_t newline = text.find('\n', position);
    std::string line = newline == std::string::npos ? text.substr(position)
                                                    : text.substr(position, newline - position);
    if (newline == std::string::npos) position = text.size() + 1;
    else position = newline + 1;
    if (!line.empty() && line.back() == '\r') line.pop_back();
    const std::string trimmed = TrimAscii(line);
    if (trimmed.empty() || trimmed[0] == '#' || trimmed[0] == ';' || trimmed[0] == '[') continue;
    const size_t equals = trimmed.find('=');
    if (equals == std::string::npos) continue;
    std::string key = TrimAscii(trimmed.substr(0, equals));
    std::string value = TrimAscii(trimmed.substr(equals + 1));
    const size_t inline_comment = value.find_first_of("#;");
    if (inline_comment != std::string::npos) value = TrimAscii(value.substr(0, inline_comment));
    key = LowerAscii(key);
    if (key == "enabled") config.enabled = value == "1";
    else if (key == "privacy_consent") config.privacy_consent = value == "1";
    else if (key == "on_demand") config.on_demand = value == "1";
    else if (key == "auto_trigger") config.auto_trigger = value == "1";
    else if (key == "hotkey") {
      // Boolean UI key (default 1): 0/1 plus the usual true/false spellings.
      const std::string lower = LowerAscii(value);
      config.hotkey.enabled =
          lower == "1" || lower == "true" || lower == "on" || lower == "yes";
    } else if (key == "include_context") config.include_context = value == "1";
    else if (key == "endpoint") config.endpoint = value;
    else if (key == "api_key") config.api_key = value;
    else if (key == "model") config.model = value;
    else if (key == "mode") {
      const std::string lower = LowerAscii(value);
      if (lower == "auto" || lower == "sentence" || lower == "correct") config.mode = lower;
      else config.mode = "auto";
    }
    else if (key == "max") {
      unsigned long number = 0;
      if (ParseUnsigned(value, number)) {
        if (number < kMinMax) number = kMinMax;
        if (number > kMaxMax) number = kMaxMax;
        config.max_candidates = static_cast<unsigned>(number);
      }
    } else if (key == "timeout_ms") {
      unsigned long number = 0;
      if (ParseUnsigned(value, number)) {
        if (number < kMinTimeoutMs) number = kMinTimeoutMs;
        if (number > kMaxTimeoutMs) number = kMaxTimeoutMs;
        config.timeout_ms = static_cast<unsigned>(number);
      }
    }
    // Unknown keys are intentionally ignored.
  }
  return config;
}

inline std::string ReadConfigBytes() {
  HANDLE file = CreateFileW(ConfigPath().c_str(), GENERIC_READ,
                            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                            nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
  if (file == INVALID_HANDLE_VALUE) return {};
  std::string bytes;
  char chunk[4096];
  for (;;) {
    DWORD got = 0;
    if (!ReadFile(file, chunk, sizeof(chunk), &got, nullptr)) break;
    if (got == 0) break;
    const size_t room = kMaxConfigBytes - bytes.size();
    if (room == 0) break;
    const size_t take = got < room ? static_cast<size_t>(got) : room;
    bytes.append(chunk, take);
    if (take < got) break;
  }
  CloseHandle(file);
  return bytes;
}

// Missing file, unreadable file or enabled != 1 yields the default (disabled)
// configuration. No network or pipe activity happens for that result.
inline Config LoadConfig() { return ParseConfig(ReadConfigBytes()); }

inline bool DecodeUtf8(const std::string& in, std::wstring& out) {
  out.clear();
  if (in.empty()) return true;
  if (in.size() > static_cast<size_t>(0x7fffffff)) return false;
  const int length = static_cast<int>(in.size());
  const int count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, in.data(), length, nullptr, 0);
  if (count <= 0) return false;
  std::wstring decoded(static_cast<size_t>(count), L'\0');
  if (MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, in.data(), length, &decoded[0], count) != count)
    return false;
  out.swap(decoded);
  return true;
}

inline std::string EncodeUtf8(const std::wstring& in) {
  if (in.empty()) return {};
  if (in.size() > static_cast<size_t>(0x7fffffff)) return {};
  const int length = static_cast<int>(in.size());
  const int count = WideCharToMultiByte(CP_UTF8, 0, in.data(), length, nullptr, 0, nullptr, nullptr);
  if (count <= 0) return {};
  std::string encoded(static_cast<size_t>(count), '\0');
  if (WideCharToMultiByte(CP_UTF8, 0, in.data(), length, &encoded[0], count, nullptr, nullptr) != count)
    return {};
  return encoded;
}

// Returns true when a decoded cloud candidate is safe to display and learn
// from: non-empty, bounded, no control characters or lone surrogates.
inline bool IsSafeCandidate(const std::wstring& text) {
  if (text.empty() || text.size() > kMaxCandidateChars) return false;
  bool has_visible = false;
  for (size_t i = 0; i < text.size(); ++i) {
    const wchar_t c = text[i];
    if (c < 0x20 || c == 0x7f || (c >= 0x80 && c <= 0x9f)) return false;
    if (c >= 0xd800 && c <= 0xdbff) {
      if (i + 1 >= text.size() || text[i + 1] < 0xdc00 || text[i + 1] > 0xdfff) return false;
      ++i;
      has_visible = true;
      continue;
    }
    if (c >= 0xdc00 && c <= 0xdfff) return false;
    if (c == 0x2028 || c == 0x2029) return false;
    if (c != L' ' && c != 0x3000) has_visible = true;
  }
  return has_visible;
}

struct Cancel {
  const std::atomic<bool>* flag = nullptr;
  const std::atomic<uint64_t>* generation = nullptr;
  uint64_t expected_generation = 0;

  bool cancelled() const noexcept {
    if (flag && flag->load(std::memory_order_acquire)) return true;
    if (generation && generation->load(std::memory_order_acquire) != expected_generation) return true;
    return false;
  }
};

enum class Status {
  Ok,
  Error,           // ERR response or a broken pipe / I/O failure
  Timeout,         // timeout_ms elapsed while connecting, writing or reading
  Cancelled,       // stop flag or generation changed
  ConnectFailed,   // pipe absent / access denied while connecting
  ProtocolError,   // response line too long or not OK/ERR
  SequenceMismatch // response seq did not match the request seq
};

struct QueryResult {
  Status status = Status::ConnectFailed;
  uint64_t seq = 0;
  std::vector<std::wstring> candidates;
  std::wstring message;
};

// Sleeps for ms while observing cancellation in short slices. Returns false if
// cancellation was observed before the delay elapsed.
inline bool DelayWithCancel(unsigned ms, const Cancel& cancel) {
  const uint64_t deadline = GetTickCount64() + ms;
  for (;;) {
    if (cancel.cancelled()) return false;
    const uint64_t now = GetTickCount64();
    if (now >= deadline) return true;
    const uint64_t left = deadline - now;
    Sleep(static_cast<DWORD>(left > 10 ? 10 : left));
  }
}

enum class WaitState { Done, Timeout, Cancelled, Failed };

inline void ReapOverlapped(HANDLE pipe, OVERLAPPED& overlapped) noexcept {
  DWORD ignored = 0;
  (void)GetOverlappedResult(pipe, &overlapped, &ignored, TRUE);
}

// Waits for an overlapped operation in short slices so an outdated request can
// be abandoned quickly. On timeout/cancel the pending I/O is cancelled and
// reaped before the caller closes the handle.
inline WaitState WaitOverlapped(HANDLE pipe, OVERLAPPED& overlapped, uint64_t deadline,
                                const Cancel& cancel) noexcept {
  for (;;) {
    if (cancel.cancelled()) {
      (void)CancelIoEx(pipe, &overlapped);
      ReapOverlapped(pipe, overlapped);
      return WaitState::Cancelled;
    }
    const uint64_t now = GetTickCount64();
    if (now >= deadline) {
      (void)CancelIoEx(pipe, &overlapped);
      ReapOverlapped(pipe, overlapped);
      return WaitState::Timeout;
    }
    const uint64_t left = deadline - now;
    const DWORD slice = static_cast<DWORD>(left > 25 ? 25 : left);
    const DWORD waited = WaitForSingleObject(overlapped.hEvent, slice);
    if (waited == WAIT_OBJECT_0) return WaitState::Done;
    if (waited == WAIT_FAILED) {
      (void)CancelIoEx(pipe, &overlapped);
      ReapOverlapped(pipe, overlapped);
      return WaitState::Failed;
    }
  }
}

inline Status StatusFromWait(WaitState state) noexcept {
  switch (state) {
    case WaitState::Timeout: return Status::Timeout;
    case WaitState::Cancelled: return Status::Cancelled;
    default: return Status::Error;
  }
}

// Synchronous (on the calling worker thread) one-request/one-response exchange.
// timeout_ms bounds connect + write + read in total. This never sleeps on the
// UI thread: callers run it from the job thread launched by StartQuery.
inline QueryResult Query(const std::wstring& pipe_name, uint64_t seq, const std::string& code,
                         const std::string& context, unsigned max_candidates, unsigned timeout_ms,
                         const std::string& mode,
                         const Cancel& cancel) {
  QueryResult result;
  result.seq = seq;
  if (pipe_name.empty()) {
    result.status = Status::ConnectFailed;
    return result;
  }
  if (cancel.cancelled()) {
    result.status = Status::Cancelled;
    return result;
  }
  const uint64_t timeout = timeout_ms ? timeout_ms : kDefaultTimeoutMs;
  const uint64_t deadline = GetTickCount64() + timeout;

  HANDLE pipe = INVALID_HANDLE_VALUE;
  for (;;) {
    pipe = CreateFileW(pipe_name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                       OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
    if (pipe != INVALID_HANDLE_VALUE) break;
    const DWORD error = GetLastError();
    if (error == ERROR_PIPE_BUSY) {
      (void)WaitNamedPipeW(pipe_name.c_str(), 20);
    } else if (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND) {
      Sleep(10);
    } else {
      result.status = Status::ConnectFailed;
      return result;
    }
    if (GetTickCount64() >= deadline) {
      result.status = Status::Timeout;
      return result;
    }
    if (cancel.cancelled()) {
      result.status = Status::Cancelled;
      return result;
    }
  }
  struct HandleClose {
    HANDLE handle = INVALID_HANDLE_VALUE;
    ~HandleClose() { if (handle != INVALID_HANDLE_VALUE && handle != nullptr) CloseHandle(handle); }
  };
  HandleClose pipe_guard{pipe};
  HANDLE event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
  if (!event) {
    result.status = Status::ConnectFailed;
    return result;
  }
  HandleClose event_guard{event};
  DWORD read_mode = PIPE_READMODE_BYTE;
  (void)SetNamedPipeHandleState(pipe, &read_mode, nullptr, nullptr);

  std::string request;
  request.reserve(32 + code.size() + context.size());
  request += "CAND\t";
  request += std::to_string(static_cast<unsigned long long>(seq));
  request += '\t';
  for (char c : code) {
    const unsigned char u = static_cast<unsigned char>(c);
    if (u >= 0x21 && u < 0x7f && c != '\t') request += c;
  }
  request += '\t';
  for (char c : context) {
    const unsigned char u = static_cast<unsigned char>(c);
    if (u >= 0x20 && u != 0x7f) request += c;
  }
  request += '\t';
  request += std::to_string(max_candidates);
  if (mode == "sentence" || mode == "correct") {
    request += '\t';
    request += mode;
  }
  request += "\n";

  OVERLAPPED write_overlapped{};
  write_overlapped.hEvent = event;
  (void)ResetEvent(event);
  DWORD written = 0;
  BOOL wrote = WriteFile(pipe, request.data(), static_cast<DWORD>(request.size()),
                         &written, &write_overlapped);
  if (!wrote) {
    const DWORD error = GetLastError();
    if (error != ERROR_IO_PENDING) {
      result.status = Status::Error;
      return result;
    }
    const WaitState state = WaitOverlapped(pipe, write_overlapped, deadline, cancel);
    if (state != WaitState::Done) {
      result.status = StatusFromWait(state);
      return result;
    }
    if (!GetOverlappedResult(pipe, &write_overlapped, &written, FALSE)) {
      result.status = Status::Error;
      return result;
    }
  }
  if (written != request.size()) {
    result.status = Status::Error;
    return result;
  }

  std::string line;
  line.reserve(512);
  bool complete = false;
  for (;;) {
    char buffer[4096];
    DWORD got = 0;
    OVERLAPPED read_overlapped{};
    read_overlapped.hEvent = event;
    (void)ResetEvent(event);
    BOOL read = ReadFile(pipe, buffer, static_cast<DWORD>(sizeof(buffer)), &got, &read_overlapped);
    if (!read) {
      const DWORD error = GetLastError();
      if (error == ERROR_IO_PENDING) {
        const WaitState state = WaitOverlapped(pipe, read_overlapped, deadline, cancel);
        if (state != WaitState::Done) {
          result.status = StatusFromWait(state);
          return result;
        }
        if (!GetOverlappedResult(pipe, &read_overlapped, &got, FALSE)) {
          const DWORD overlapped_error = GetLastError();
          if (overlapped_error == ERROR_BROKEN_PIPE || overlapped_error == ERROR_PIPE_NOT_CONNECTED ||
              overlapped_error == ERROR_HANDLE_EOF) {
            got = 0;
          } else {
            result.status = Status::Error;
            return result;
          }
        }
      } else if (error == ERROR_BROKEN_PIPE || error == ERROR_PIPE_NOT_CONNECTED ||
                 error == ERROR_HANDLE_EOF) {
        got = 0;
      } else {
        result.status = Status::Error;
        return result;
      }
    }
    if (got == 0) break; // peer closed the pipe
    line.append(buffer, got);
    const size_t newline = line.find('\n');
    if (newline != std::string::npos) {
      if (newline > kMaxResponseBytes) {
        result.status = Status::ProtocolError;
        return result;
      }
      line.resize(newline);
      complete = true;
      break;
    }
    if (line.size() > kMaxResponseBytes) {
      result.status = Status::ProtocolError;
      return result;
    }
  }
  if (!complete && line.empty()) {
    result.status = Status::Error;
    return result;
  }
  if (!line.empty() && line.back() == '\r') line.pop_back();

  const size_t first_tab = line.find('\t');
  if (first_tab == std::string::npos) {
    result.status = Status::ProtocolError;
    return result;
  }
  const std::string kind = line.substr(0, first_tab);
  const size_t second_tab = line.find('\t', first_tab + 1);
  const std::string seq_text = second_tab == std::string::npos
                                   ? line.substr(first_tab + 1)
                                   : line.substr(first_tab + 1, second_tab - first_tab - 1);
  uint64_t response_seq = 0;
  if (!ParseU64(seq_text, response_seq) || response_seq != seq) {
    result.status = Status::SequenceMismatch;
    return result;
  }
  if (kind == "ERR") {
    result.status = Status::Error;
    if (second_tab != std::string::npos) (void)DecodeUtf8(line.substr(second_tab + 1), result.message);
    return result;
  }
  if (kind != "OK") {
    result.status = Status::ProtocolError;
    return result;
  }
  result.status = Status::Ok;
  if (second_tab == std::string::npos) return result;
  const std::string packed = line.substr(second_tab + 1);
  size_t start = 0;
  while (start < packed.size()) {
    const size_t separator = packed.find('\x1f', start);
    const std::string raw = separator == std::string::npos
                                ? packed.substr(start)
                                : packed.substr(start, separator - start);
    start = separator == std::string::npos ? packed.size() : separator + 1;
    if (raw.empty() || raw.size() > kMaxCandidateBytes) continue;
    std::wstring wide;
    if (!DecodeUtf8(raw, wide)) continue;
    if (!IsSafeCandidate(wide)) continue;
    if (std::find(result.candidates.begin(), result.candidates.end(), wide) != result.candidates.end())
      continue;
    result.candidates.push_back(std::move(wide));
  }
  return result;
}

} // namespace superassist::recovery::cloud
