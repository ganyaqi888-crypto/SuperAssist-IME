#include "habit_engine.h"

#include <algorithm>
#include <charconv>
#include <chrono>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <limits>
#include <sstream>
#include <string_view>
#include <system_error>
#include <utility>

#if defined(_WIN32)
#include <cstddef>
#include <memory>
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#endif

namespace superassist::habit {
namespace {

constexpr char kUtf8Bom[] = "\xEF\xBB\xBF";
constexpr char kTempSuffix[] = ".tmp";

std::string EscapeField(std::string_view value) {
  std::string escaped;
  escaped.reserve(value.size());
  for (const char c : value) {
    switch (c) {
      case '\\':
        escaped += "\\\\";
        break;
      case '\t':
        escaped += "\\t";
        break;
      case '\n':
        escaped += "\\n";
        break;
      case '\r':
        escaped += "\\r";
        break;
      default:
        escaped.push_back(c);
        break;
    }
  }
  return escaped;
}

bool UnescapeField(std::string_view value, std::string& out) {
  out.clear();
  out.reserve(value.size());
  for (std::size_t i = 0; i < value.size(); ++i) {
    const char c = value[i];
    if (c != '\\') {
      out.push_back(c);
      continue;
    }
    if (++i >= value.size()) return false;
    switch (value[i]) {
      case '\\':
        out.push_back('\\');
        break;
      case 't':
        out.push_back('\t');
        break;
      case 'n':
        out.push_back('\n');
        break;
      case 'r':
        out.push_back('\r');
        break;
      default:
        return false;  // Unknown escape: treat the whole line as corrupt.
    }
  }
  return true;
}

void StripLineEnding(std::string& line) {
  while (!line.empty() && (line.back() == '\r' || line.back() == '\n')) {
    line.pop_back();
  }
}

std::vector<std::string_view> SplitFields(std::string& line) {
  std::vector<std::string_view> fields;
  std::size_t start = 0;
  while (true) {
    const std::size_t tab = line.find('\t', start);
    if (tab == std::string::npos) {
      fields.emplace_back(line.data() + start, line.size() - start);
      break;
    }
    fields.emplace_back(line.data() + start, tab - start);
    start = tab + 1;
  }
  return fields;
}

template <typename T>
bool ParseInteger(std::string_view text, T& value) {
  if (text.empty()) return false;
  const char* first = text.data();
  const char* last = first + text.size();
  const std::from_chars_result result = std::from_chars(first, last, value);
  return result.ec == std::errc() && result.ptr == last;
}

void RemoveQuietly(const std::filesystem::path& path) {
  std::error_code error;
  std::filesystem::remove(path, error);
}

// Replaces `target` with `temp` in one step. On Windows the CRT's rename does
// not reliably replace an existing destination, so use MoveFileExW, which is
// atomic on the same volume and replaces the target when asked to.
bool ReplaceFileAtomically(const std::filesystem::path& temp,
                           const std::filesystem::path& target) {
#if defined(_WIN32)
  return MoveFileExW(temp.c_str(), target.c_str(),
                     MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != 0;
#else
  return std::rename(temp.c_str(), target.c_str()) == 0;
#endif
}

#if defined(_WIN32)
// Write and publish the same checked file object. Existing readers retain the
// old snapshot. Ordinary Save() does not use this path.
bool PublishSnapshot(const std::filesystem::path& temp,
                     const std::filesystem::path& target, const std::string& bytes) {
  constexpr bool flushSnapshot = true;  // Flush data before publishing the staged snapshot.
  if (!target.is_absolute() || target.native().size() >= 32768 || bytes.size() > 65536)
    return false;
  struct RenameInfo {
    DWORD flags;
    HANDLE root;
    DWORD bytes;
    wchar_t name[32768];
  };
  static_assert(offsetof(RenameInfo, name) == offsetof(FILE_RENAME_INFO, FileName));
  auto info = std::make_unique<RenameInfo>();
  info->flags = 0x1 | 0x2;  // REPLACE_IF_EXISTS | POSIX_SEMANTICS
  info->root = nullptr;
  info->bytes = static_cast<DWORD>(target.native().size() * sizeof(wchar_t));
  std::copy_n(target.c_str(), target.native().size() + 1, info->name);
  const HANDLE h = CreateFileW(temp.c_str(), GENERIC_WRITE | DELETE,
                               FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr,
                               OPEN_ALWAYS, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
  if (h == INVALID_HANDLE_VALUE) return false;
  BY_HANDLE_FILE_INFORMATION attrs{};
  DWORD written = 0;
  const bool staged = GetFileInformationByHandle(h, &attrs) && attrs.nNumberOfLinks == 1 &&
      !(attrs.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) &&
      !attrs.nFileSizeHigh && attrs.nFileSizeLow <= 65536 &&
      WriteFile(h, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr) &&
      written == bytes.size() && (attrs.nFileSizeLow <= written || SetEndOfFile(h)) &&
      (!flushSnapshot || FlushFileBuffers(h));
  const bool published = staged && SetFileInformationByHandle(
      h, static_cast<FILE_INFO_BY_HANDLE_CLASS>(22), info.get(),
      static_cast<DWORD>(offsetof(RenameInfo, name) + sizeof(wchar_t)) + info->bytes);
  const DWORD error = GetLastError();
  CloseHandle(h);
  if (published) return true;
  // Unsupported systems keep the regular write-through rename. A failed
  // staging attempt leaves the previous snapshot intact and reusable temp.
  if (staged && (error == ERROR_INVALID_PARAMETER || error == ERROR_NOT_SUPPORTED ||
                 error == ERROR_INVALID_FUNCTION)) return ReplaceFileAtomically(temp, target);
  return false;
}
#endif

}  // namespace

HabitEngine::HabitEngine(Clock clock) : clock_(std::move(clock)) {
  if (!clock_) {
    clock_ = [] {
      return static_cast<std::int64_t>(
          std::chrono::duration_cast<std::chrono::seconds>(
              std::chrono::system_clock::now().time_since_epoch())
              .count());
    };
  }
}

std::int64_t HabitEngine::Now() const { return clock_(); }

void HabitEngine::Observe(const std::string& schemaId, const std::string& code,
                          const std::string& candidate, EventType eventType) {
  if (eventType != EventType::Commit) return;  // Cancel/Preview never count.
  State& state = states_[Key{schemaId, code, candidate}];
  if (state.commitCount < std::numeric_limits<std::uint64_t>::max()) {
    ++state.commitCount;
  }
  state.lastUsed = Now();
}

bool HabitEngine::Pin(const std::string& schemaId, const std::string& code,
                      const std::string& candidate) {
  State& state = states_[Key{schemaId, code, candidate}];
  if (state.pinOrder != 0) return false;  // Already pinned: keep its place.
  state.pinOrder = nextPinOrder_++;
  return true;
}

bool HabitEngine::Unpin(const std::string& schemaId, const std::string& code,
                        const std::string& candidate) {
  const auto found = states_.find(Key{schemaId, code, candidate});
  if (found == states_.end() || found->second.pinOrder == 0) return false;
  found->second.pinOrder = 0;
  return true;
}

std::vector<std::string> HabitEngine::Rank(
    const std::string& schemaId, const std::string& code,
    const std::vector<std::string>& candidates) const {
  std::vector<std::string> ranked;
  ranked.reserve(candidates.size());
  std::vector<bool> placed(candidates.size(), false);

  // 1. Pinned candidates, in the order the user pinned them. Every occurrence
  //    of a pinned text is moved, so the output stays a permutation of input.
  std::vector<std::pair<std::uint64_t, std::string>> pins;
  for (const auto& item : states_) {
    if (item.first.schemaId == schemaId && item.first.code == code &&
        item.second.pinOrder != 0) {
      pins.emplace_back(item.second.pinOrder, item.first.candidate);
    }
  }
  std::sort(pins.begin(), pins.end(),
            [](const auto& left, const auto& right) {
              if (left.first != right.first) return left.first < right.first;
              return left.second < right.second;  // Defensive determinism.
            });
  for (const auto& pin : pins) {
    for (std::size_t i = 0; i < candidates.size(); ++i) {
      if (!placed[i] && candidates[i] == pin.second) {
        placed[i] = true;
        ranked.push_back(candidates[i]);
      }
    }
  }

  // 2. Learned candidates by count descending. Collecting in input order and
  //    using a stable sort keeps equal counts in the supplied order.
  struct Learned {
    std::size_t index;
    std::uint64_t count;
  };
  std::vector<Learned> learned;
  for (std::size_t i = 0; i < candidates.size(); ++i) {
    if (placed[i]) continue;
    const auto found = states_.find(Key{schemaId, code, candidates[i]});
    if (found != states_.end() && found->second.commitCount >= kCommitThreshold) {
      learned.push_back(Learned{i, found->second.commitCount});
    }
  }
  std::stable_sort(learned.begin(), learned.end(),
                   [](const Learned& left, const Learned& right) {
                     return left.count > right.count;
                   });
  for (const auto& item : learned) {
    placed[item.index] = true;
    ranked.push_back(candidates[item.index]);
  }

  // 3. Everyone else, in the supplied order.
  for (std::size_t i = 0; i < candidates.size(); ++i) {
    if (!placed[i]) ranked.push_back(candidates[i]);
  }
  return ranked;
}

bool HabitEngine::Save(const std::string& path) const {
  return SaveInternal(path, false);
}

bool HabitEngine::SaveSnapshot(const std::string& path) const {
  return SaveInternal(path, true);
}

bool HabitEngine::SaveInternal(const std::string& path, [[maybe_unused]] bool snapshot) const {
  if (path.empty()) return false;
  const std::filesystem::path target = std::filesystem::u8path(path);
  std::filesystem::path temp = target;
  temp += kTempSuffix;

  const auto serialize = [&](std::ostream& out) {
    out << kFileHeader << '\n';
    for (const auto& item : states_) {
      out << EscapeField(item.first.schemaId) << '\t'
          << EscapeField(item.first.code) << '\t'
          << EscapeField(item.first.candidate) << '\t'
          << item.second.commitCount << '\t' << item.second.lastUsed << '\t'
          << item.second.pinOrder << '\n';
    }
  };
#if defined(_WIN32)
  if (snapshot) {
    std::ostringstream out;
    serialize(out);
    return out.good() && PublishSnapshot(temp, target, out.str());
  }
#endif
  std::ofstream out(temp, std::ios::binary | std::ios::trunc);
  if (!out) return false;
  serialize(out);
  out.flush();
  const bool wrote = out.good();
  out.close();
  if (!wrote || out.fail()) {
    RemoveQuietly(temp);
    return false;
  }

  if (!ReplaceFileAtomically(temp, target)) {
    RemoveQuietly(temp);
    return false;
  }
  return true;
}

bool HabitEngine::Load(const std::string& path) {
  if (path.empty()) return false;
  std::ifstream in(std::filesystem::u8path(path), std::ios::binary);
  return LoadFromStream(in);
}

bool HabitEngine::LoadFromStream(std::istream& in) {
  if (!in) return false;

  std::string line;
  if (!std::getline(in, line)) return false;  // Missing/empty: keep memory.
  StripLineEnding(line);
  if (line.compare(0, sizeof(kUtf8Bom) - 1, kUtf8Bom) == 0) {
    line.erase(0, sizeof(kUtf8Bom) - 1);
  }
  if (line != kFileHeader) return false;  // Unknown version: keep memory.

  // Parse into a staging map first: a corrupt line must never leave a partial
  // update in the live state, and the merge below cannot be half applied.
  std::map<Key, State> loaded;
  std::uint64_t maxPinOrder = 0;
  while (std::getline(in, line)) {
    StripLineEnding(line);
    if (line.empty()) continue;
    if (line.front() == '#') continue;  // Tolerated comment line.

    const std::vector<std::string_view> fields = SplitFields(line);
    if (fields.size() != 5 && fields.size() != 6) continue;

    std::string schemaId;
    std::string code;
    std::string candidate;
    if (!UnescapeField(fields[0], schemaId) ||
        !UnescapeField(fields[1], code) ||
        !UnescapeField(fields[2], candidate)) {
      continue;
    }

    State state;
    if (!ParseInteger(fields[3], state.commitCount) ||
        !ParseInteger(fields[4], state.lastUsed)) {
      continue;
    }
    if (fields.size() == 6 && !ParseInteger(fields[5], state.pinOrder)) {
      continue;
    }

    Key key{std::move(schemaId), std::move(code), std::move(candidate)};
    if (state.pinOrder > maxPinOrder) maxPinOrder = state.pinOrder;
    loaded[key] = state;
  }
  if (in.bad()) return false;  // A read error: keep memory untouched.

  for (auto& item : loaded) {
    states_[std::move(item.first)] = item.second;
  }
  if (maxPinOrder > 0 && maxPinOrder >= nextPinOrder_) {
    nextPinOrder_ = maxPinOrder == std::numeric_limits<std::uint64_t>::max()
                        ? maxPinOrder
                        : maxPinOrder + 1;
  }
  return true;
}

std::uint64_t HabitEngine::Count(const std::string& schemaId,
                                 const std::string& code,
                                 const std::string& candidate) const {
  const State* state = Find(Key{schemaId, code, candidate});
  return state == nullptr ? 0 : state->commitCount;
}

bool HabitEngine::IsPinned(const std::string& schemaId, const std::string& code,
                           const std::string& candidate) const {
  const State* state = Find(Key{schemaId, code, candidate});
  return state != nullptr && state->pinOrder != 0;
}

std::vector<Entry> HabitEngine::Entries() const {
  std::vector<Entry> entries;
  entries.reserve(states_.size());
  for (const auto& item : states_) {
    entries.push_back(Entry{item.first.schemaId, item.first.code,
                            item.first.candidate, item.second.commitCount,
                            item.second.lastUsed, item.second.pinOrder});
  }
  return entries;
}

const HabitEngine::State* HabitEngine::Find(const Key& key) const {
  const auto found = states_.find(key);
  return found == states_.end() ? nullptr : &found->second;
}

}  // namespace superassist::habit
