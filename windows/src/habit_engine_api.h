#pragma once
// Process-wide singleton facade over superassist::habit::HabitEngine.
//
// This is the integration surface a Windows TSF front end or a Core server may
// call. It owns one HabitEngine instance, serialises every access with a mutex
// and never lets an engine failure escape: when the engine is missing, was not
// loaded, or its state file is corrupt, habit_rank() returns the caller's list
// unchanged (identity order) and habit_observe() simply returns false.
//
// Threading model (see docs/HABIT-ENGINE-CONTRACT.md):
//   * HabitEngine itself is not thread safe; the facade holds a mutex for the
//     whole duration of every engine call, so all four entry points are safe to
//     call concurrently from any thread.
//   * habit_rank() is meant to be called on the candidate/menu building path;
//     it only reorders an in-memory vector and never performs I/O.
//   * habit_flush() performs disk I/O and must not run on the TSF UI thread.
//
// The state file format is the atomic, versioned TSV written by HabitEngine
// ("SUPERASSIST-HABIT-1"). Paths are UTF-8. Call habit_load() once after startup to
// point the facade at the per-user state file; a failed load is not fatal.
//
// This singleton is process local. TSF loads its DLL into every host process,
// so an in-process deployment keeps one independent state per application; see
// the contract document for why the recommended deployment is a single Core
// service process that owns the state.

#include <cstdint>
#include <string>
#include <vector>

namespace superassist::habit_api {

// ABI/facade revision. Bump when a function's behaviour or signature changes.
inline constexpr int kHabitApiVersion = 1;

// What kind of event happened. Only Commit counts towards a habit; Cancel and
// Preview are accepted and ignored, so callers can forward every event without
// deciding whether it is safe to count.
enum class EventKind { Commit, Cancel, Preview };

// Returns kHabitApiVersion.
int habit_api_version() noexcept;

// Records one selection event for (schema, code, candidate).
// Only EventKind::Commit increments the commit count and stamps lastUsed.
// Empty schema/code/candidate are rejected. Returns true when the event was
// accepted by the engine, false on invalid input or an internal failure.
bool habit_observe(const std::string& schema, const std::string& code,
                   const std::string& candidate, EventKind kind);

// Returns a permutation of `original` (same size, same multiset of strings):
//   1. explicitly pinned candidates, in pin order,
//   2. habit-active candidates (commit count >= 4), by count descending,
//   3. everything else in the supplied order.
// Pins/learned entries for candidates absent from `original` are skipped and
// nothing is injected. Never throws; returns `original` on any failure.
//
// `code` is the code of the segment being composed, already normalised by the
// caller (see docs/HABIT-ENGINE-CONTRACT.md); the facade does not normalise it
// because the engine must keep the caller's key stable across the session.
std::vector<std::string> habit_rank(const std::string& schema,
                                    const std::string& code,
                                    const std::vector<std::string>& original);

// Writes the whole state atomically to the path remembered by habit_load()
// (the sibling .tmp file is replaced with a rename; a partial write leaves the
// previous file untouched). Missing parent directories are created.
// Returns false when no path was ever supplied or on any I/O failure.
bool habit_flush();

// Remembers `path` (UTF-8) and merges its contents into the current state.
// Missing/empty/unknown-version files return false and leave the in-memory
// state unchanged; a corrupt line is skipped rather than discarding the file.
// The path is remembered even when the load fails, so a later habit_flush()
// can create a fresh state file there.
bool habit_load(const std::string& path);

// Clears the in-memory state and forgets the path. Intended for tests and for
// a user-visible "clear habits" action; it does not delete the file.
void habit_reset() noexcept;

// Introspection for settings UI and tests. Pins are normally written by the
// settings page or loaded from the state file.
std::uint64_t habit_count(const std::string& schema, const std::string& code,
                          const std::string& candidate);
bool habit_pin(const std::string& schema, const std::string& code,
               const std::string& candidate);
bool habit_unpin(const std::string& schema, const std::string& code,
                 const std::string& candidate);

}  // namespace superassist::habit_api
