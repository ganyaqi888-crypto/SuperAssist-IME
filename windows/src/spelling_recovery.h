// Included inside superassist::recovery. Only after the private connection
// has failed. Never replay a selection, commit text, keep a stale page,
// or read outside a positively verified, still-owned composition.
class NativeProcessor::SpellingRecovery final : public ITfEditSession {
  using Revision=unsigned long long;
  template<class T> struct Ref {
    T* p=nullptr;
    ~Ref(){if(p)p->Release();}
  };
  std::atomic<ULONG> refs_{1};
  NativeProcessor& owner;
  ITfContext* ctx;
  ITfComposition* composition;
  const Revision generation,ticket;
  const unsigned nonce,session;
  WPARAM operation;
  bool accepted=false;
  SpellingRecovery(NativeProcessor& p,ITfContext* c,Revision gen,Revision rev,WPARAM key)
    :owner(p),ctx(c),composition(p.composition_),generation(gen),ticket(rev),nonce(p.nonce_),session(p.session_),operation(key){
    owner.AddRef();ctx->AddRef();composition->AddRef();
  }
  ~SpellingRecovery(){composition->Release();ctx->Release();owner.Release();}
  bool Current() const noexcept {
    const auto& p=owner;
    return p.manager_ && p.focus_document_ && p.focus_==ctx && p.composition_context_==ctx &&
           p.composition_==composition && p.generation_==generation &&
           p.preedit_revision_==ticket && p.last_edit_==ticket && p.pending_commits_.use_count()<=1 &&
           p.core_ && p.core_==p.owned_client_.get() && p.core_->disconnected() &&
           p.nonce_==nonce && session && p.session_==session && (p.plain_keys_ || p.partial_spelling_) && !p.core_page_ && !p.highlight_moved_ &&
           !p.private_lead_ && !p.remote_promoted_ && !p.english_ && !p.punctuation_ &&
           p.input_window_ && p.input_window_==InputWindow() && !ShortcutModifierDown() &&
           !(GetKeyState(VK_SHIFT)&0x8000);
  }
  bool Verified(TfEditCookie cookie,ITfRange* range) const {
    if(!Current() || !TypeableFlags(ctx,true))return false;
    Ref<ITfDocumentMgr> doc;
    Ref<ITfContext> top;
    if(!Current() || owner.manager_->GetFocus(&doc.p)!=S_OK || !doc.p ||
       !SameComObject(doc.p,owner.focus_document_) || doc.p->GetTop(&top.p)!=S_OK ||
       !SameComObject(top.p,ctx) || !Current())return false;
    TF_SELECTION s{};
    ULONG count=0;
    const auto hr=ctx->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&s,&count);
    Ref<ITfRange> caret{s.range};
    BOOL empty=FALSE,equal=FALSE;
    if(hr!=S_OK || count!=1 || !caret.p || s.style.fInterimChar ||
       caret.p->IsEmpty(cookie,&empty)!=S_OK || !empty ||
       range->IsEqualEnd(cookie,caret.p,TF_ANCHOR_START,&equal)!=S_OK || !equal)return false;
    Ref<ITfReadOnlyProperty> prop;
    return Current() && TypeableFlags(ctx,true) &&
           ctx->GetAppProperty(scopeId,&prop.p)==S_OK && prop.p &&
           ScopeValueAllowed(prop.p,cookie,caret.p,true,true) && Current();
  }
  HRESULT TryWrite(TfEditCookie cookie,WPARAM key){
    auto& p=owner;
    if(!Current() || p.QueueAfterPending(ctx) || !Current())return E_ACCESSDENIED;
    if(p.raw_input_.empty() || p.raw_input_.size()>=smart::MaxCode ||
       p.preedit_.size()>2*smart::MaxCode || p.inline_preedit_!=p.preedit_ ||
       (!p.partial_spelling_ && p.selection_code_.size()!=p.raw_input_.size()))return E_ACCESSDENIED;
    size_t used=0;
    if(p.partial_spelling_){
      // Undo the uncommitted segmentation locally. Never submit the previously
      // selected prefix, nor derive any spelling from surrounding document text.
      size_t start=0;
      while(start<p.preedit_.size() && p.preedit_[start]>=0x4e00 && p.preedit_[start]<=0x9fff)++start;
      std::wstring tail;
      for(auto c:p.preedit_.substr(start))if(c!=L' ' && c!=L'\'')tail+=c;
      if(!start || tail.empty() || tail.size()>=p.raw_input_.size() ||
         p.raw_input_.compare(p.raw_input_.size()-tail.size(),tail.size(),tail)!=0)return E_ACCESSDENIED;
      used=p.raw_input_.size();
    }else for(auto c:p.preedit_){
      if(c==L' '||c==L'\'')continue;
      if(c<L'a'||c>L'z'||used>=p.raw_input_.size()||c!=p.raw_input_[used]||
         c!=wchar_t(p.selection_code_[used]))return E_ACCESSDENIED;
      ++used;
    }
    if(used!=p.raw_input_.size())return E_ACCESSDENIED;
    Ref<ITfRange> range;
    if(composition->GetRange(&range.p)!=S_OK || !range.p || !Verified(cookie,range.p))return E_ACCESSDENIED;
    // Only this owned range can be read. A host callback during validation
    // may change its contents even with an edit cookie. Check again last.
    const auto matches=[&](const std::wstring& expected){
      std::array<wchar_t,2*smart::MaxCode+1> actual{};
      ULONG read=0;
      return Current() && expected.size()<actual.size() &&
             range.p->GetText(cookie,0,actual.data(),ULONG(expected.size()+1),&read)==S_OK &&
             Current() && read==expected.size() &&
             std::equal(expected.begin(),expected.end(),actual.begin());
    };
    if(!matches(p.preedit_))return E_ACCESSDENIED;
    // Esc and a one-letter Backspace already mean clear. The caller
    // performs the existing guarded cleanup, without another request.
    if(key==VK_ESCAPE || (key==VK_BACK && used==1)){
      accepted=true;
      return S_OK;
    }
    auto input=p.raw_input_;
    auto code=p.partial_spelling_?std::string(input.begin(),input.end()):p.selection_code_;
    const bool append=key>='A' && key<='Z';
    const bool mutate=append || key==VK_BACK;
    if(append){
      code+=char(key-'A'+'a');input+=wchar_t(code.back());
    }else if(key==VK_BACK){
      code.pop_back();input.pop_back();
    }
    std::vector<std::string> candidates;
    bool more=false;
    auto local=QuickCore::Resume(std::move(code),nonce+1,candidates,more);
    std::vector<std::wstring> display;
    for(auto& word:candidates)display.push_back(StrictUtf8ToWide(word));
    // On a failed pick, Delete at the end, or PageDown, keep the exact
    // uncommitted spelling in place. Only an explicit later action may
    // deliver anything to the host. No SetText on this path.
    auto shown=mutate?input:p.preedit_,verified=shown;
    if(!Verified(cookie,range.p) || !matches(p.preedit_))return E_ACCESSDENIED;
    if(mutate && p.WritePreedit(ctx,composition,range.p,cookie,input)!=S_OK)return E_FAIL;
    accepted=true;
    // If the host changed the field while accepting the write, cleanup
    // must compare the just-acknowledged text, never the previous spelling.
    if(p.generation_!=generation || p.preedit_revision_!=ticket ||
       p.composition_!=composition || p.composition_context_!=ctx)return TF_E_DISCONNECTED;
    p.inline_preedit_=std::move(verified);
    // SetText can return S_OK after a synchronous host replacement.
    // A later key must never reuse that range as our spelling.
    if(!Verified(cookie,range.p) || !matches(shown)){
      p.RejectSensitiveEdit(ctx,generation,cookie);
      return E_ACCESSDENIED;
    }
    p.QuarantineEngine();
    p.partial_spelling_=false;
    p.owned_client_.reset();p.owned_transport_.reset();
    p.last_restart_ms_=p.failed_version_.empty()?GetTickCount64():0;
    p.quick_client_=std::move(local);p.core_=p.quick_client_.get();p.session_=1;p.retired_session_=0;
    p.raw_input_=std::move(input);p.preedit_=std::move(shown);p.candidates_=std::move(display);
    p.selection_code_.clear();p.display_order_.clear();p.highlighted_=p.candidates_.empty()?-1:0;
    p.nonce_=nonce+1;p.core_page_=0;p.has_more_=more;p.last_edit_=++p.preedit_revision_;
    p.ForgetToken();p.correction_.Clear();p.private_lead_=true;
    return S_OK;
  }
 public:
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override {
    if(!out)return E_POINTER;
    *out=nullptr;
    if(iid!=IID_IUnknown && iid!=IID_ITfEditSession)return E_NOINTERFACE;
    *out=static_cast<ITfEditSession*>(this);AddRef();return S_OK;
  }
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{const auto n=--refs_;if(!n)delete this;return n;}
  STDMETHODIMP DoEditSession(TfEditCookie cookie) override {
    const auto tail=operation;operation=0;
    if(!tail || cookie==TF_INVALID_COOKIE)return TF_E_DISCONNECTED;
    try{return TryWrite(cookie,tail);}catch(...){return E_FAIL;}
  }
  static bool Run(NativeProcessor& p,ITfContext* ctx,Revision gen,Revision rev,WPARAM key){
    if(!ctx || !p.composition_ || !p.nonce_ || p.nonce_>=UINT32_MAX-1)return false;
    if((key<'A' || key>'Z') && key!=VK_BACK && key!=VK_DELETE && key!=VK_NEXT &&
       key!=VK_ESCAPE && key!=VK_SPACE)return false;
    auto* check=new(std::nothrow) SpellingRecovery(p,ctx,gen,rev,key);
    if(!check)return false;
    HRESULT result=E_FAIL;
    if(check->Current())
      (void)ctx->RequestEditSession(p.client_id_,check,TF_ES_SYNC|TF_ES_READWRITE,&result);
    // No later callback may write after returning the key to the host.
    check->operation=0;
    const bool ok=check->accepted;
    check->Release();
    if(ok && p.core_ && p.core_==p.quick_client_.get() && gen==p.generation_ &&
       p.preedit_revision_==rev+1){
      try{p.RefreshCandidateUi();}catch(...){p.EndCandidateUi();}
    }
    return ok;
  }
};

