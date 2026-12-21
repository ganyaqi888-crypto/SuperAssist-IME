#include "habit_engine_api.h"

#include "habit_engine.h"

#include <filesystem>
#include <mutex>
#include <string>
#include <vector>

namespace superassist::habit_api {
namespace {

// One engine plus its mutex and the state path last passed to habit_load().
// The mutex also protects `path`, so load/flush can race with observe/rank
// without a separate lock.
struct Facade {
  std::mutex mutex;
  habit::HabitEngine engine;
  std::string path;
};

Facade& Instance() {
  static Facade facade;
  return facade;
}

bool IsUsable(const std::string& value) { return !value.empty(); }

bool ToEventType(EventKind kind, habit::EventType* out) {
  switch (kind) {
    case EventKind::Commit:
      *out = habit::EventType::Commit;
      return true;
    case EventKind::Cancel:
      *out = habit::EventType::Cancel;
      return true;
    case EventKind::Preview:
      *out = habit::EventType::Preview;
      return true;
  }
  return false;
}

}  // namespace

int habit_api_version() noexcept { return kHabitApiVersion; }

bool habit_observe(const std::string& schema, const std::string& code,
                   const std::string& candidate, EventKind kind) {
  if (!IsUsable(schema) || !IsUsable(code) || !IsUsable(candidate)) {
    return false;
  }
  habit::EventType type;
  if (!ToEventType(kind, &type)) {
    return false;
  }
  try {
    Facade& facade = Instance();
    const std::lock_guard<std::mutex> lock(facade.mutex);
    facade.engine.Observe(schema, code, candidate, type);
    return true;
  } catch (...) {
    // The engine must never take the input process down with it.
    return false;
  }
}

std::vector<std::string> habit_rank(const std::string& schema,
                                    const std::string& code,
                                    const std::vector<std::string>& original) {
  if (!IsUsable(schema) || !IsUsable(code) || original.empty()) {
    return original;
  }
  try {
    Facade& facade = Instance();
    const std::lock_guard<std::mutex> lock(facade.mutex);
    return facade.engine.Rank(schema, code, original);
  } catch (...) {
    return original;
  }
}

bool habit_flush() {
  try {
    Facade& facade = Instance();
    const std::lock_guard<std::mutex> lock(facade.mutex);
    if (facade.path.empty()) {
      return false;
    }
    std::error_code ec;
    const std::filesystem::path path = std::filesystem::u8path(facade.path);
    const std::filesystem::path parent = path.parent_path();
    if (!parent.empty()) {
      std::filesystem::create_directories(parent, ec);
      if (ec) {
        return false;
      }
    }
    return facade.engine.Save(facade.path);
  } catch (...) {
    return false;
  }
}

bool habit_load(const std::string& path) {
  if (path.empty()) {
    return false;
  }
  try {
    Facade& facade = Instance();
    const std::lock_guard<std::mutex> lock(facade.mutex);
    // Remember the path first: a missing file still leaves flush() able to
    // create a fresh state file at the configured location.
    facade.path = path;
    return facade.engine.Load(path);
  } catch (...) {
    return false;
  }
}

void habit_reset() noexcept {
  try {
    Facade& facade = Instance();
    const std::lock_guard<std::mutex> lock(facade.mutex);
    facade.engine = habit::HabitEngine();
    facade.path.clear();
  } catch (...) {
    // noexcept: a failure here only means state was not fully cleared.
  }
}

std::uint64_t habit_count(const std::string& schema, const std::string& code,
                          const std::string& candidate) {
  try {
    Facade& facade = Instance();
    const std::lock_guard<std::mutex> lock(facade.mutex);
    return facade.engine.Count(schema, code, candidate);
  } catch (...) {
    return 0;
  }
}

bool habit_pin(const std::string& schema, const std::string& code,
               const std::string& candidate) {
  try {
    Facade& facade = Instance();
    const std::lock_guard<std::mutex> lock(facade.mutex);
    return facade.engine.Pin(schema, code, candidate);
  } catch (...) {
    return false;
  }
}

bool habit_unpin(const std::string& schema, const std::string& code,
                 const std::string& candidate) {
  try {
    Facade& facade = Instance();
    const std::lock_guard<std::mutex> lock(facade.mutex);
    return facade.engine.Unpin(schema, code, candidate);
  } catch (...) {
    return false;
  }
}

}  // namespace superassist::habit_api
