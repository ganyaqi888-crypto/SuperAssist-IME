#pragma once
#include <filesystem>

namespace superassist::recovery {
// Optional local dictionaries are shared by the front-end and all installed
// engines. Only a versioned engine is two levels below the install directory.
inline std::filesystem::path LocalAssetsDirectory(const std::filesystem::path& home) {
  const auto parent=home.parent_path();
  return parent.filename()==L"engines" ? parent.parent_path() : home;
}
}
