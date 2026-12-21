#pragma once

#include <cstddef>
#include <string>
#include <vector>

#if defined(_WIN32) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
#include "habit_engine.h"
#include "safe_learning.h"
#include <windows.h>
#include <algorithm>
#include <cwchar>
#include <atomic>
#include <memory>
#include <filesystem>
#include <sstream>
#include <numeric>
#include <utility>

namespace superassist::recovery::confirmed_detail {
namespace fs = std::filesystem;
inline constexpr char schema[] = "superassist_pinyin_5";
inline constexpr std::size_t maxEntries = 512;

inline bool SingleCode(const std::string& code) {
  return code.size() == 1 && code[0] >= 'a' && code[0] <= 'z';
}

inline bool SingleHan(const std::string& text) {
  if (text.size() != 3 && text.size() != 4) return false;
  wchar_t units[2]{};
  const int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text.data(),
                                    static_cast<int>(text.size()), units, 2);
  if (n == 1) {
    const auto c = units[0];
    return (0x3400 <= c && c <= 0x4dbf) || (0x4e00 <= c && c <= 0x9fff) ||
           (0xf900 <= c && c <= 0xfaff);
  }
  if (n != 2 || units[0] < 0xd800 || units[0] > 0xdbff) return false;
  const auto c = 0x10000 + ((units[0] - 0xd800) << 10) + (units[1] - 0xdc00);
  return (0x20000 <= c && c <= 0x2a6df) || (0x2a700 <= c && c <= 0x2ee5f) ||
         (0x2f800 <= c && c <= 0x2fa1f) || (0x30000 <= c && c <= 0x3347f);
}

inline fs::path EnvironmentPath(const wchar_t* variable) {
  const DWORD size = GetEnvironmentVariableW(variable, nullptr, 0);
  if (!size || size > 32768) return {};
  std::wstring value(size, L'\0');
  const DWORD length = GetEnvironmentVariableW(variable, value.data(), size);
  if (!length || length >= size) return {};
  value.resize(length);
  return fs::path(value);
}

inline bool PlainDirectory(const fs::path& path) {
  const DWORD attrs = GetFileAttributesW(path.c_str());
  return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) &&
         !(attrs & FILE_ATTRIBUTE_REPARSE_POINT);
}

inline fs::path StoreDirectory(bool create) {
#if defined(SUPERASSIST_HABIT_TEST_ONLY)
  // A test build can never select the user's store, even with both flags set.
  const auto root = EnvironmentPath(L"SUPERASSIST_HABIT_TEST_ROOT");
  const auto temp = fs::temp_directory_path();
  const auto relative = root.lexically_relative(temp);
  if (relative.empty() || relative == L"." || *relative.begin() == L"..") return {};
#else
  const auto root = EnvironmentPath(L"LOCALAPPDATA");
#endif
  if (!root.is_absolute() || root.root_name().native().size() != 2 ||
      GetDriveTypeW(root.root_path().c_str()) != DRIVE_FIXED) return {};
  auto current = root.root_path();
  for (const auto& part : root.relative_path()) {
    if (part.empty()) continue;
    if (part.native().back() == L'.' || part.native().back() == L' ' ||
        part.native().find(L':') != std::wstring::npos) return {};
    current /= part;
    if (!PlainDirectory(current)) return {};
  }
#if !defined(SUPERASSIST_HABIT_TEST_ONLY)
  current /= L"SuperAssist-Native";
  if (create) fs::create_directory(current);
  if (!PlainDirectory(current)) return {};
#endif
  current /= L"confirmed-habits";
  if (create) fs::create_directory(current);
  return PlainDirectory(current) ? current : fs::path{};
}

// Document writes wait up to 20 ms for the writer mutex. The immediate
// file lock guards other sessions and nested calls on the same thread. Never
// issue a pending lock request that would have to be drained after a timeout.
class FileLock {
 public:
  FileLock(const fs::path& directory, bool writing, DWORD budget = 20) {
    const auto file = directory / L"habits.lock";
    handle_ = CreateFileW(file.c_str(), GENERIC_READ | GENERIC_WRITE,
                          FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS,
                          FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (handle_ == INVALID_HANDLE_VALUE) return;
    BY_HANDLE_FILE_INFORMATION info{};
    if (!GetFileInformationByHandle(handle_, &info) || info.nNumberOfLinks != 1 ||
        (info.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY))) return;
    wchar_t name[96]{};
    if (swprintf(name, 96, L"Local\\SuperAssist-Confirmed-%08lx-%08lx%08lx",
                 info.dwVolumeSerialNumber, info.nFileIndexHigh, info.nFileIndexLow) <= 0) return;
    mutex_ = CreateMutexW(nullptr, FALSE, name);
    if (!mutex_) return;
    const DWORD result = WaitForSingleObject(mutex_, writing ? budget : 0);
    timed_out_ = result == WAIT_TIMEOUT;
    if (result != WAIT_OBJECT_0 && result != WAIT_ABANDONED) return;
    owned_ = true;
    OVERLAPPED request{};
    ok_ = LockFileEx(handle_, LOCKFILE_EXCLUSIVE_LOCK | LOCKFILE_FAIL_IMMEDIATELY,
                     0, 1, 0, &request) != 0;
  }
  FileLock(const FileLock&) = delete;
  FileLock& operator=(const FileLock&) = delete;
  ~FileLock() {
    if (ok_) {
      OVERLAPPED request{};
      UnlockFileEx(handle_, 0, 1, 0, &request);
    }
    if (owned_) ReleaseMutex(mutex_);
    if (handle_ != INVALID_HANDLE_VALUE) CloseHandle(handle_);

    if (mutex_) CloseHandle(mutex_);
  }
  bool TimedOut() const { return timed_out_; }
  explicit operator bool() const { return ok_; }
 private:
  HANDLE handle_ = INVALID_HANDLE_VALUE;
  HANDLE mutex_ = nullptr;
  bool timed_out_ = false;
  bool owned_ = false;
  bool ok_ = false;
};

inline std::string Utf8Path(const fs::path& file) {
  const auto bytes = file.u8string();
  return std::string(bytes.begin(), bytes.end());
}

// Check the actual link count. Some MinGW filesystem implementations report
// one for every regular file, including hard-linked staging files.
inline bool PrivateHandle(HANDLE handle, DWORD& size, bool* detached = nullptr) {
  BY_HANDLE_FILE_INFORMATION info{};
  if (!GetFileInformationByHandle(handle, &info)) return false;
  if (detached) *detached = info.nNumberOfLinks == 0;
  if (info.nNumberOfLinks != 1 ||
      (info.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) ||
      info.nFileSizeHigh || info.nFileSizeLow > 64 * 1024) return false;
  size = info.nFileSizeLow;
  return true;
}

inline bool PrivateFile(const fs::path& path) {
  const HANDLE handle = CreateFileW(path.c_str(), FILE_READ_ATTRIBUTES,
                                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                    nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
  if (handle == INVALID_HANDLE_VALUE) return false;
  DWORD size = 0;
  const bool valid = PrivateHandle(handle, size);
  CloseHandle(handle);
  return valid;
}

// Writers publish by atomic replacement. Inspect and read the same file object,
// then close it before parsing. Never compare a new path lookup to old bytes.
inline bool Load(const fs::path& file, habit::HabitEngine& engine, bool allowNew,
                 std::size_t* size_out = nullptr) {
  if (size_out) *size_out = 0;
  std::string actual;
  for (int attempt = 0; attempt < 2; ++attempt) {
    struct ReadHandle {
      HANDLE value;
      ~ReadHandle() { if (value != INVALID_HANDLE_VALUE) CloseHandle(value); }
    } handle{CreateFileW(file.c_str(), GENERIC_READ,
                        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                        nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr)};
    if (handle.value == INVALID_HANDLE_VALUE)
      return allowNew && GetLastError() == ERROR_FILE_NOT_FOUND;
    DWORD size = 0, bytes = 0;
    bool detached = false;
    if (!PrivateHandle(handle.value, size, &detached) || !size) {
      // A concurrent POSIX rename can detach the just-opened file before the
      // metadata query. Open its successor once. Never accept a linked file.
      if (detached && !attempt) continue;
      return false;
    }
    actual.resize(size + 1);
    if (!ReadFile(handle.value, actual.data(), size + 1, &bytes, nullptr) || bytes != size)
      return false;
    actual.resize(size);
    break;
  }
  std::istringstream input(actual);
  if (!engine.LoadFromStream(input)) return false;
  // The common parser tolerates invalid lines; reject any noncanonical input.
  const auto entries = engine.Entries();
  if (entries.size() > maxEntries) return false;
  std::string expected = std::string(habit::kFileHeader) + '\n';
  for (const auto& row : entries) {
    if (row.schemaId != schema || !SingleCode(row.code) || !SingleHan(row.candidate) ||
        !row.commitCount || row.lastUsed < 0 || row.pinOrder) return false;
    expected += row.schemaId + '\t' + row.code + '\t' + row.candidate + '\t' +
                std::to_string(row.commitCount) + '\t' + std::to_string(row.lastUsed) + "\t0\n";
  }
  if (actual != expected) return false;
  if (size_out) *size_out = entries.size();
  return true;
}
}  // namespace superassist::recovery::confirmed_detail
#endif

namespace superassist::recovery {
// The caller owns schema, selection identity, and editor acknowledgement.
// This adapter contains no independent scoring or learned-state cache.
class ConfirmedHabits {
 public:
  std::vector<std::size_t> Order(const std::string& code,
                                 const std::vector<std::string>& candidates,std::string* preferred=nullptr) noexcept {
    if(preferred)preferred->clear();
#if defined(_WIN32) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
    using namespace confirmed_detail;
    try {
      if (!SingleCode(code) || candidates.size() < 2 || candidates.size() > 64) return {};
      std::vector<std::size_t> slots;
      std::vector<std::string> words;
      for (std::size_t i = 0; i < candidates.size(); ++i) {
        if (!SingleHan(candidates[i])) continue;
        slots.push_back(i);
        words.push_back(candidates[i]);
      }
      if (words.size() < 2) return {};
      const auto directory = StoreDirectory(false);
      if (directory.empty()) return {};
      // The bridge owns cloud.tsv. It contains only counts from OTHER
      // devices. Never fold its rows into habits.tsv or a retry job.
      habit::HabitEngine engine, peers;
      const bool local=Load(directory / L"habits.tsv", engine, true);
      bool remote=Load(directory / L"cloud.tsv", peers, false);
      if (remote) {
        for (const auto& e:peers.Entries()) {
          if (!learning::SafePair(e.code,e.candidate) || e.lastUsed!=0 ||
              e.commitCount>1000000) { remote=false; break; }
        }
      }
      if (!local && !remote) return {};
      auto votes=[&](const std::string& word) {
        if (!learning::SafePair(code,word)) return std::uint64_t{0};
        const std::uint64_t here=local ? engine.Count(schema,code,word) : 0;
        const std::uint64_t other=remote ? peers.Count(schema,code,word) : 0;
        const std::uint64_t count=here>UINT64_MAX-other ? UINT64_MAX : here+other;
        // A local explicit correction takes effect on the next composition.
        // Peer-only observations still need corroboration before promotion.
        return here || count>=habit::kCommitThreshold ? count : std::uint64_t{0};
      };
      auto ranked=words;
      std::stable_sort(ranked.begin(),ranked.end(),[&](const auto& a,const auto& b){
        const auto x=votes(a), y=votes(b);
        if(x!=y)return x>y;
        if(x && local){
          std::int64_t ax=0,by=0;
          for(const auto& row:engine.Entries())if(row.code==code){
            if(row.candidate==a)ax=row.lastUsed;
            if(row.candidate==b)by=row.lastUsed;
          }
          if(ax!=by)return ax>by;
        }
        return false;
      });
      if(preferred && local){
        // A deliberately selected, approved local character can be recalled
        // from later pages. Peer-only data may never synthesize a new item.
        auto visible=votes(ranked.front());
        for(const auto& row:engine.Entries()){
          if(row.code!=code || !row.commitCount || !learning::SafePair(code,row.candidate) ||
             std::find(words.begin(),words.end(),row.candidate)!=words.end())continue;
          auto total=votes(row.candidate);
          if(total>visible){visible=total;*preferred=row.candidate;}
        }
      }
      if (ranked == words || ranked.size() != words.size()) return {};
      std::vector<std::size_t> order(candidates.size());
      std::iota(order.begin(), order.end(), std::size_t{0});
      for (std::size_t i = 0; i < ranked.size(); ++i) {
        // Preserve the native identity of duplicate candidates, in order.
        auto match = std::find(words.begin(), words.end(), ranked[i]);
        if (match == words.end()) return {};
        order[slots[i]] = slots[static_cast<std::size_t>(match - words.begin())];
        match->clear();
      }
      return order;
    } catch (...) { if(preferred)preferred->clear();return {}; }
#else
    (void)code;
    (void)candidates;
    return {};
#endif
  }

  bool Confirm(const std::string& code, const std::string& candidate) noexcept {
    bool busy = false;
    return SaveOnce(code, candidate, 20, busy);
  }

#if defined(_WIN32) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
  enum class WriteResult { Saved, Pending, Rejected };

  // A timeout while acquiring the mutex is the only case known to have made
  // no change and worth retrying. No document or TSF objects cross threads.
  WriteResult AfterCommit(const std::string& code, const std::string& candidate) noexcept {
    bool busy = false;
    if (SaveOnce(code, candidate, 20, busy)) return WriteResult::Saved;
    if (!busy) return WriteResult::Rejected;
    if (inFlight.fetch_add(1) >= 8) {
      --inFlight;
      return WriteResult::Rejected;
    }
    Retry* job = nullptr;
    try {
      job = new Retry{code, candidate, nullptr};
    } catch (...) { --inFlight; return WriteResult::Rejected; }
    // Retain the exact module containing this callback until it has returned.
    const auto anchor = reinterpret_cast<LPCWSTR>(&inFlight);
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, anchor, &job->module)) {
      if (TrySubmitThreadpoolCallback(&RunRetry, job, nullptr)) return WriteResult::Pending;
      if (job->module != GetModuleHandleW(nullptr)) FreeLibrary(job->module);
    }
    delete job;
    --inFlight;
    return WriteResult::Rejected;
  }
#if defined(SUPERASSIST_HABIT_TEST_ONLY)
  static unsigned PendingForTest() noexcept { return inFlight.load(); }
#endif
 private:
  struct Retry { std::string code, candidate; HMODULE module; };
  static inline std::atomic<unsigned> inFlight{0};
  static void CALLBACK RunRetry(PTP_CALLBACK_INSTANCE call, PVOID data) noexcept {
    std::unique_ptr<Retry> job(static_cast<Retry*>(data));
    if (job->module != GetModuleHandleW(nullptr))
      FreeLibraryWhenCallbackReturns(call, job->module);
    bool busy = false;
    (void)SaveOnce(job->code, job->candidate, 500, busy);
    --inFlight;
  }
#else
 private:
#endif
  static bool SaveOnce(const std::string& code, const std::string& candidate,
                       unsigned long budget, bool& busy) noexcept {
    busy = false;
    (void)budget;
#if defined(_WIN32) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
    using namespace confirmed_detail;
    try {
      if (!SingleCode(code) || !SingleHan(candidate) || !learning::SafePair(code,candidate)) return false;
      const auto directory = StoreDirectory(true);
      if (directory.empty()) return false;
      const auto file = directory / L"habits.tsv";
      habit::HabitEngine engine;
      const auto temp = directory / L"habits.tsv.tmp";
      std::size_t size = 0;
      FileLock lock(directory, true, budget);
      if (!lock) { busy = lock.TimedOut(); return false; }
      if (!Load(file, engine, true, &size)) return false;
      const auto count = engine.Count(schema, code, candidate);
      if (count == UINT64_MAX || (!count && size >= maxEntries)) return false;
      // A crash may leave a partial staging file behind. Save can reuse it
      // under the lock, but must never truncate linked or redirected data.
      const DWORD attributes = GetFileAttributesW(temp.c_str());
      if (attributes == INVALID_FILE_ATTRIBUTES) {
        if (GetLastError() != ERROR_FILE_NOT_FOUND) return false;
      } else if (!PrivateFile(temp)) {
        return false;
      }
      engine.Observe(schema, code, candidate, habit::EventType::Commit);
      return engine.SaveSnapshot(Utf8Path(file));
    } catch (...) { return false; }
#else
    (void)code;
    (void)candidate;
    return false;
#endif
  }
};
}  // namespace superassist::recovery
