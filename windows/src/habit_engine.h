#pragma once
// Portable per-(schema, input code) candidate habit learning policy prototype.
//
// The policy is deliberately free of any particular language, schema, code or
// candidate literal:
//   * Observe() records state for whatever strings the caller passes;
//   * only EventType::Commit counts ("主动选" = an accepted selection), while
//     Cancel and Preview are ignored completely;
//   * a candidate becomes learned for a (schema, code) once its commit count
//     reaches kCommitThreshold (4, i.e. "more than 3 times");
//   * Rank() only reorders the supplied list and never injects or removes a
//     candidate.
//
// Rank order:
//   1. candidates explicitly pinned for the (schema, code), in the order the
//      user pinned them;
//   2. learned candidates, by commit count descending; equal counts keep the
//      order of the supplied list (stable);
//   3. all remaining candidates, in the order of the supplied list.
//
// Pins, counts and learned state are isolated per schema id and per input code.
// Save()/Load() use a versioned, escaped TSV file and an atomic temp + rename
// replace. The clock is injectable so tests are deterministic; lastUsed is
// recorded only and never takes part in ordering.

#include <cstdint>
#include <functional>
#include <iosfwd>
#include <map>
#include <string>
#include <tuple>
#include <vector>

namespace superassist::habit {

enum class EventType { Commit, Cancel, Preview };

// "同一输入码主动选同一候选超过 3 次": the fourth committed selection starts
// the habit. Kept as a named constant so callers and tests share one value.
inline constexpr std::uint64_t kCommitThreshold = 4;

// First line of the persisted file. The "-1" suffix is the format version.
inline constexpr char kFileHeader[] = "SUPERASSIST-HABIT-1";

struct Entry {
  std::string schemaId;
  std::string code;
  std::string candidate;
  std::uint64_t commitCount = 0;
  std::int64_t lastUsed = 0;   // Seconds from the injected clock; recorded only.
  std::uint64_t pinOrder = 0;  // 0 = not pinned; ascending = pin order.
};

class HabitEngine {
 public:
  // Returns Unix seconds. An empty clock means the system clock.
  using Clock = std::function<std::int64_t()>;

  explicit HabitEngine(Clock clock = {});

  // Records one selection event. Only Commit increments the count (and stamps
  // lastUsed); Cancel and Preview return without touching any state, so they
  // cannot change existing weights.
  void Observe(const std::string& schemaId, const std::string& code,
               const std::string& candidate, EventType eventType);

  // Pins a candidate for a (schema, code). Returns false when it was already
  // pinned; an existing count is kept. Pin order is the call order.
  bool Pin(const std::string& schemaId, const std::string& code,
           const std::string& candidate);
  // Removes a pin but keeps the learned count. Returns false when not pinned.
  bool Unpin(const std::string& schemaId, const std::string& code,
             const std::string& candidate);

  // Returns a permutation of `candidates` as described at the top of this file.
  // Pinned/learned candidates missing from `candidates` are skipped.
  std::vector<std::string> Rank(
      const std::string& schemaId, const std::string& code,
      const std::vector<std::string>& candidates) const;

  // Writes the whole state atomically (sibling temp file + replace). Returns
  // false on any I/O failure, leaving the previous file untouched.
  bool Save(const std::string& path) const;
  bool SaveSnapshot(const std::string& path) const;

  // Merges a persisted file into the current state. Missing, empty, unreadable
  // and unknown-version files are rejected without changing memory. Bad data
  // lines are skipped; valid lines are merged over matching keys. Returns true
  // when the file was opened and its version was understood.
  bool Load(const std::string& path);
  // Use exactly the same parser on an already acquired file snapshot.
  bool LoadFromStream(std::istream& in);

  // Introspection helpers (0 / false when the entry does not exist).
  std::uint64_t Count(const std::string& schemaId, const std::string& code,
                      const std::string& candidate) const;
  bool IsPinned(const std::string& schemaId, const std::string& code,
                const std::string& candidate) const;
  // Every entry, ordered by (schema, code, candidate), for round-trip checks.
  std::vector<Entry> Entries() const;

 private:
  bool SaveInternal(const std::string& path, bool snapshot) const;
  struct Key {
    std::string schemaId;
    std::string code;
    std::string candidate;

    bool operator<(const Key& other) const {
      return std::tie(schemaId, code, candidate) <
             std::tie(other.schemaId, other.code, other.candidate);
    }
  };

  struct State {
    std::uint64_t commitCount = 0;
    std::int64_t lastUsed = 0;
    std::uint64_t pinOrder = 0;
  };

  std::int64_t Now() const;
  const State* Find(const Key& key) const;

  Clock clock_;
  std::map<Key, State> states_;
  std::uint64_t nextPinOrder_ = 1;
};

}  // namespace superassist::habit
