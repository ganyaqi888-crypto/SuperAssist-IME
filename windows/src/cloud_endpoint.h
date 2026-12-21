#pragma once
// Message-only window owned by the TSF apartment thread plus the shared state
// used by cloud worker threads. Unlike toolbar_endpoint.h this endpoint
// accepts ordinary PostMessage notifications: the background pipe worker
// never calls into the processor, it only stores a generation-tagged Reply
// under a mutex and posts kCommand. The window handler then takes that reply
// on the STA thread. No pointer or application text crosses the boundary in
// the message itself.
#include "cloud_client.h"
#include <cstdio>
#include <memory>
#include <mutex>
#include <new>
#include <utility>

namespace superassist::recovery::cloud {

inline constexpr UINT_PTR kDelayTimer=0x328;
inline constexpr UINT kCommand = WM_APP + 0x328;

struct Reply {
  uint64_t generation = 0;
  uint64_t seq = 0;
  std::string code;
  unsigned max_candidates = 0;
  std::vector<std::wstring> candidates;
};

// Shared between the processor and its detached pipe jobs. Jobs keep a
// shared_ptr<State>, so they never touch a destroyed NativeProcessor; the HWND
// is cleared under the mutex when the endpoint stops. A job with an outdated
// generation is dropped here and again on the STA thread.
struct State {
  std::wstring pipe;
  std::atomic<uint64_t> generation{0};
  std::atomic<bool> stopped{false};
  std::atomic<uint64_t> next_seq{1};
  std::mutex mutex;
  HWND window = nullptr;
  Reply reply;
  bool has_reply = false;

  bool TakeReply(uint64_t expected_generation, Reply& out) {
    std::lock_guard<std::mutex> lock(mutex);
    if (!has_reply || reply.generation != expected_generation) return false;
    out = std::move(reply);
    reply = Reply{};
    has_reply = false;
    return true;
  }

  bool Publish(Reply&& incoming) {
    std::lock_guard<std::mutex> lock(mutex);
    if (stopped.load(std::memory_order_acquire) || !window) return false;
    if (generation.load(std::memory_order_acquire) != incoming.generation) return false;
    reply = std::move(incoming);
    has_reply = true;
    if (!PostMessageW(window, kCommand, 0, 0)) {
      has_reply = false;
      reply = Reply{};
      return false;
    }
    return true;
  }
};

struct QueryJob {
  std::shared_ptr<State> state;
  uint64_t generation = 0;
  std::string code;
  std::string context;
  unsigned max_candidates = 0;
  unsigned timeout_ms = 0;
  bool automatic = true;
  std::string mode = "auto";
};

// Worker thread entry point. The job owns all request data; the only shared
// object is State. All exceptions are contained so CreateThread never unwinds.
inline DWORD WINAPI QueryJobProc(void* parameter) {
  std::unique_ptr<QueryJob> job(static_cast<QueryJob*>(parameter));
  if (!job || !job->state) return 0;
  try {
    const std::shared_ptr<State>& state = job->state;
    Cancel cancel;
    cancel.flag = &state->stopped;
    cancel.generation = &state->generation;
    cancel.expected_generation = job->generation;
    // Debounce is handled by the TSF apartment timer before launching a worker.
    if (cancel.cancelled()) return 0;
    std::wstring pipe;
    {
      std::lock_guard<std::mutex> lock(state->mutex);
      if (state->stopped.load(std::memory_order_acquire) || !state->window) return 0;
      if (state->generation.load(std::memory_order_acquire) != job->generation) return 0;
      pipe = state->pipe;
    }
    if (pipe.empty()) return 0;
    const auto live=LoadConfig();
    if(!live.usable() || (job->automatic && !live.auto_trigger) ||
       (!job->context.empty() && !live.include_context) || cancel.cancelled())return 0;
    const uint64_t seq = state->next_seq.fetch_add(1, std::memory_order_acq_rel);
    const QueryResult result = Query(pipe, seq, job->code, job->context, job->max_candidates,
                                     job->timeout_ms, job->mode, cancel);
    if (result.status != Status::Ok || cancel.cancelled()) return 0;
    Reply reply;
    reply.generation = job->generation;
    reply.seq = seq;
    reply.code = job->code;
    reply.max_candidates = job->max_candidates;
    reply.candidates = result.candidates;
    (void)state->Publish(std::move(reply));
  } catch (...) {
    // A failed cloud request must never affect the input method.
  }
  return 0;
}

// Launches a detached worker (the thread handle is closed immediately; the
// job is freed by QueryJobProc). Returns false only when no thread could be
// created. Must be called from the STA thread, but the created thread does
// not touch the processor.
inline bool StartQuery(const std::shared_ptr<State>& state, uint64_t generation, std::string code,
                       std::string context, unsigned max_candidates, unsigned timeout_ms,
                       bool debounce, std::string mode = "auto") {
  if (!state) return false;
  QueryJob* job = new (std::nothrow)
      QueryJob{state, generation, std::move(code), std::move(context), max_candidates, timeout_ms,
               debounce, std::move(mode)};
  if (!job) return false;
  HANDLE thread = CreateThread(nullptr, 0, &QueryJobProc, job, 0, nullptr);
  if (!thread) {
    delete job;
    return false;
  }
  CloseHandle(thread);
  return true;
}

class Endpoint {
 public:
  using Handler = LRESULT (*)(void*, UINT, WPARAM, LPARAM) noexcept;

 private:
  HWND window_ = nullptr;
  HINSTANCE instance_ = nullptr;
  void* owner_ = nullptr;
  Handler handler_ = nullptr;
  std::shared_ptr<State> state_;
  wchar_t name_[100]{};
  inline static thread_local Endpoint* current_ = nullptr;

  static LRESULT CALLBACK Proc(HWND h, UINT msg, WPARAM w, LPARAM l) noexcept {
    if (msg == WM_CLOSE) return 0;
    auto* p = current_;
    if (p && p->window_ == h && (msg == kCommand || (msg==WM_TIMER && w==kDelayTimer))) {
      // Posted notifications are expected here; do NOT require
      // InSendMessageEx(ISMEX_SEND) like the toolbar endpoint does.
      return p->handler_(p->owner_, msg, w, l);
    }
    if (msg == WM_NCDESTROY && p && p->window_ == h) {
      current_ = nullptr;
      p->window_ = nullptr;
    }
    return DefWindowProcW(h, msg, w, l);
  }

 public:
  Endpoint() = default;
  Endpoint(const Endpoint&) = delete;
  Endpoint& operator=(const Endpoint&) = delete;
  ~Endpoint() { Stop(); }

  bool Start(void* owner, Handler handler, const std::shared_ptr<State>& state) noexcept {
    if (!owner || !handler || !state || current_ || window_) return false;
    if (swprintf(name_, 100, L"SuperAssist.Cloud.1127.%lu",
                 static_cast<unsigned long>(GetCurrentThreadId())) <= 0)
      return false;
    instance_ = GetModuleHandleW(nullptr);
    if (!instance_) return false;
    WNDCLASSW cls{};
    cls.lpfnWndProc = Proc;
    cls.hInstance = instance_;
    cls.lpszClassName = name_;
    if (!RegisterClassW(&cls)) {
      WNDCLASSW existing{};
      if (GetLastError() != ERROR_CLASS_ALREADY_EXISTS ||
          !GetClassInfoW(instance_, name_, &existing) || existing.lpfnWndProc != Proc)
        return false;
    }
    HWND window =
        CreateWindowExW(0, name_, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, instance_, nullptr);
    if (!window) {
      UnregisterClassW(name_, instance_);
      return false;
    }
    window_ = window;
    owner_ = owner;
    handler_ = handler;
    state_ = state;
    state_->stopped.store(false, std::memory_order_release);
    {
      std::lock_guard<std::mutex> lock(state_->mutex);
      state_->window = window_;
    }
    current_ = this;
    return true;
  }

  void Stop() noexcept {
    if (window_) {
      HWND window = window_;
      window_ = nullptr;
      if (state_) {
        std::lock_guard<std::mutex> lock(state_->mutex);
        if (state_->window == window) state_->window = nullptr;
        state_->has_reply = false;
        state_->reply = Reply{};
      }
      if (current_ == this) current_ = nullptr;
      DestroyWindow(window);
      if (instance_) UnregisterClassW(name_, instance_);
      instance_ = nullptr;
    }
    state_.reset();
    owner_ = nullptr;
    handler_ = nullptr;
  }

  HWND window() const noexcept { return window_; }
  bool active() const noexcept { return window_ != nullptr; }
};

} // namespace superassist::recovery::cloud
