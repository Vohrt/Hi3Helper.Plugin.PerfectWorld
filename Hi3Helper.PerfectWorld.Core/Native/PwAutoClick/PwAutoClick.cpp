// PwAutoClick.dll — Perfect World pw_sdk Ghost Launcher & "开始游戏" auto-clicker (NTE / P5X).
//
// WHAT THIS IS
//   A tiny x64 helper DLL that the plugin injects into the vendor launcher process (NTEGame.exe /
//   NTEGlobalGame.exe / NTETWGame.exe / P5XGame.exe — all Qt 5.15.17 apps) BEFORE WinMain executes
//   (via CREATE_SUSPENDED + QueueUserAPC(LoadLibraryW), with CreateRemoteThread fallback).
//
//   It performs two jobs cleanly inside the launcher UI process (never touching the game process):
//     1. AUTO-CLICK: Captures the QML context object "BackgroudStageScheduler" (GameClientAgent) via
//        IAT hook on Qt5Qml!QQmlContext::setContextProperty and invokes "gameActionBtnClicked" via
//        Qt5Core!QMetaObject::invokeMethod(..., Qt::QueuedConnection) once the launcher reaches
//        "all ready, wait for start game". Unlike "/autoplay", this preserves the vendor's normal
//        resource & on-demand voice reconciliation.
//     2. GHOST / CLOAKED LAUNCHER (when PWAC_CLOAK=1):
//        - Installs IAT hooks on the main exe at DllMain (before WinMain) and registers an ntdll
//          LdrRegisterDllNotification callback to hook plugins\platforms\qwindows.dll the instant
//          Qt loads it — BEFORE a single HWND or tray icon is created.
//        - Cloaks top-level launcher UI windows via DwmSetWindowAttribute(DWMWA_CLOAK = 1) +
//          WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE (stripping WS_EX_APPWINDOW and deferring WS_VISIBLE
//          until after DWMWA_CLOAK is applied), rewrites activating ShowWindow/SetWindowPos calls,
//          suppresses focus stealing and tray icon flicker (Shell_NotifyIconW).
//        - Leaves Qt Quick's IsWindowVisible() / render loop / QMetaObject::invokeMethod 100%
//          intact, while empirically being 100% invisible and mouse click-through (WindowFromPoint).
//        - Automatically EXEMPTS in-game QGameCoverWnd overlays (login/QR/2FA/payment) attached to
//          an external-PID game window (SetParent / GWLP_HWNDPARENT / GW_OWNER) or shown for the
//          first time after PWAC_GAME_STARTED_EVENT is signalled.
//        - Supports instant uncloaking + foreground activation on PWAC_REVEAL_EVENT (conflict
//          dialogs such as MSI Afterburner/RTSS, unexpected update/download prompts, MessageBoxW,
//          or watchdog timeout) so the user is never stuck behind a hidden dialog.
//
// CONFIG (inherited environment variables set by LauncherAutoClickSession):
//   PWAC_OBJ                (UTF-16)  QML context-property name     default "BackgroudStageScheduler"
//   PWAC_METHOD             (ASCII)   invokable method to call       default "gameActionBtnClicked"
//   PWAC_EVENT              (UTF-16)  named ready Event              default "Local\\PwAutoClick_<pid>"
//   PWAC_LOADED_EVENT       (UTF-16)  optional Event signalled once pre-main hooks are installed
//   PWAC_GAME_STARTED_EVENT (UTF-16)  optional Event signalled once real game client exe appears
//   PWAC_REVEAL_EVENT       (UTF-16)  optional Event signalled to uncloak and reveal the launcher
//   PWAC_CLOAK              (UTF-16)  "1" enables Ghost/Cloak mode; "0"/unset keeps classic visible mode
//   PWAC_LOG                (UTF-16)  optional diagnostic log path   default "%TEMP%\\PwAutoClick.log"
//
// Links static CRT (/MT) + kernel32, user32, advapi32, dwmapi, shell32 (all mapped before DllMain).

#include <windows.h>
#include <dwmapi.h>
#include <shellapi.h>
#include <tlhelp32.h>
#include <atomic>
#include <cstdio>
#include <cstdint>
#include <cwchar>
#include <cstring>

#ifndef DWMWA_CLOAK
#define DWMWA_CLOAK 13
#endif

// ---------------------------------------------------------------------------------------------------
// Minimal ntdll LdrRegisterDllNotification declarations (avoids winternl.h conflicts).
// ---------------------------------------------------------------------------------------------------
struct PW_UNICODE_STRING
{
    USHORT Length;
    USHORT MaximumLength;
    PWSTR  Buffer;
};

struct PW_LDR_DLL_LOADED_NOTIFICATION_DATA
{
    ULONG Flags;
    const PW_UNICODE_STRING* FullDllName;
    const PW_UNICODE_STRING* BaseDllName;
    PVOID DllBase;
    ULONG SizeOfImage;
};

union PW_LDR_DLL_NOTIFICATION_DATA
{
    PW_LDR_DLL_LOADED_NOTIFICATION_DATA Loaded;
    PW_LDR_DLL_LOADED_NOTIFICATION_DATA Unloaded;
};

typedef VOID (CALLBACK* PW_LDR_DLL_NOTIFICATION_FUNCTION)(
    ULONG NotificationReason,
    const PW_LDR_DLL_NOTIFICATION_DATA* NotificationData,
    PVOID Context);

typedef LONG (NTAPI* LdrRegisterDllNotificationFn)(
    ULONG Flags,
    PW_LDR_DLL_NOTIFICATION_FUNCTION NotificationFunction,
    PVOID Context,
    PVOID* Cookie);

static constexpr ULONG kLdrDllNotificationReasonLoaded = 1;

// ---------------------------------------------------------------------------------------------------
// Verified Qt 5.15.x export symbol names (from dumpbin /exports on shipped x64 & x86 DLLs).
// ---------------------------------------------------------------------------------------------------
#ifdef _WIN64
static const char* kSym_setContextProperty =
    "?setContextProperty@QQmlContext@@QEAAXAEBVQString@@PEAVQObject@@@Z";
static const char* kSym_qmlViewSetContextProperty =
    "?setContextProperty@QmlView@@QEAAXAEBVQString@@PEAVQObject@@@Z";
static const char* kSym_utf16 =
    "?utf16@QString@@QEBAPEBGXZ";
static const char* kSym_invokeMethod =
    "?invokeMethod@QMetaObject@@SA_NPEAVQObject@@PEBDW4ConnectionType@Qt@@VQGenericArgument@@333333333@Z";
#else
static const char* kSym_setContextProperty =
    "?setContextProperty@QQmlContext@@QAEXABVQString@@PAVQObject@@@Z";
static const char* kSym_qmlViewSetContextProperty =
    "?setContextProperty@QmlView@@QAEXABVQString@@PAVQObject@@@Z";
static const char* kSym_utf16 =
    "?utf16@QString@@QBEPBGXZ";
static const char* kSym_invokeMethod =
    "?invokeMethod@QMetaObject@@SA_NPAVQObject@@PBDW4ConnectionType@Qt@@VQGenericArgument@@333333333@Z";
#endif

// ---------------------------------------------------------------------------------------------------
// Function pointer typedefs (x64 Microsoft ABI vs x86 __thiscall / __cdecl).
// ---------------------------------------------------------------------------------------------------
#ifdef _WIN64
typedef const wchar_t* (*Utf16Fn)(const void* qstringThis);
typedef void           (*SetCtxPropFn)(void* ctxThis, const void* qstringRef, void* qobject);
typedef bool           (*InvokeMethodFn)(void* obj, const char* member, int connType,
                                         void* v0, void* v1, void* v2, void* v3, void* v4,
                                         void* v5, void* v6, void* v7, void* v8, void* v9);
#else
struct QGenArg32
{
    const void* data;
    const char* name;
};
static_assert(sizeof(QGenArg32) == 8, "x86 QGenericArgument must be 8 bytes");

typedef const wchar_t* (__thiscall* Utf16Fn)(const void* qstringThis);
typedef void           (__thiscall* SetCtxPropFn)(void* ctxThis, const void* qstringRef, void* qobject);
typedef bool           (__cdecl* InvokeMethodFn)(void* obj, const char* member, int connType,
                                                 QGenArg32 v0, QGenArg32 v1, QGenArg32 v2, QGenArg32 v3, QGenArg32 v4,
                                                 QGenArg32 v5, QGenArg32 v6, QGenArg32 v7, QGenArg32 v8, QGenArg32 v9);
#endif

typedef HWND     (WINAPI* CreateWindowExWFn)(DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int, HWND, HMENU, HINSTANCE, LPVOID);
typedef BOOL     (WINAPI* ShowWindowFn)(HWND, int);
typedef BOOL     (WINAPI* SetWindowPosFn)(HWND, HWND, int, int, int, int, UINT);
typedef BOOL     (WINAPI* SetWindowPlacementFn)(HWND, const WINDOWPLACEMENT*);
#ifdef _WIN64
typedef LONG_PTR (WINAPI* SetWindowLongPtrWFn)(HWND, int, LONG_PTR);
#endif
typedef LONG     (WINAPI* SetWindowLongWFn)(HWND, int, LONG);
typedef BOOL     (WINAPI* SetForegroundWindowFn)(HWND);
typedef VOID     (WINAPI* SwitchToThisWindowFn)(HWND, BOOL);
typedef BOOL     (WINAPI* FlashWindowFn)(HWND, BOOL);
typedef BOOL     (WINAPI* FlashWindowExFn)(PFLASHWINFO);
typedef HWND     (WINAPI* SetParentFn)(HWND, HWND);
typedef int      (WINAPI* MessageBoxWFn)(HWND, LPCWSTR, LPCWSTR, UINT);
typedef BOOL     (WINAPI* ShellNotifyIconWFn)(DWORD, PNOTIFYICONDATAW);

// ---------------------------------------------------------------------------------------------------
// Global state.
// ---------------------------------------------------------------------------------------------------
static HMODULE g_selfModule     = nullptr;
static PVOID   g_dllNotifyCookie = nullptr;
static SRWLOCK g_hookLock       = SRWLOCK_INIT;
static SRWLOCK g_wndLock        = SRWLOCK_INIT;

static Utf16Fn        g_utf16             = nullptr;
static InvokeMethodFn g_invoke            = nullptr;
static SetCtxPropFn   g_origSetCtx        = nullptr;
static SetCtxPropFn   g_origQmlViewSetCtx = nullptr;
static std::atomic<void*> g_targetObj{ nullptr };

static CreateWindowExWFn    g_origCreateWindowExW    = nullptr;
static ShowWindowFn         g_origShowWindow         = nullptr;
static SetWindowPosFn       g_origSetWindowPos       = nullptr;
static SetWindowPlacementFn g_origSetWindowPlacement = nullptr;
#ifdef _WIN64
static SetWindowLongPtrWFn  g_origSetWindowLongPtrW  = nullptr;
#endif
static SetWindowLongWFn     g_origSetWindowLongW     = nullptr;
static SetForegroundWindowFn g_origSetForegroundWindow = nullptr;
static SwitchToThisWindowFn g_origSwitchToThisWindow = nullptr;
static FlashWindowFn        g_origFlashWindow        = nullptr;
static FlashWindowExFn      g_origFlashWindowEx      = nullptr;
static SetParentFn          g_origSetParent          = nullptr;
static MessageBoxWFn        g_origMessageBoxW        = nullptr;
static ShellNotifyIconWFn   g_origShellNotifyIconW   = nullptr;

static wchar_t g_objName[128]           = L"BackgroudStageScheduler";
static char    g_method[128]            = "gameActionBtnClicked";
static wchar_t g_eventName[256]         = L"";
static wchar_t g_loadedEventName[256]   = L"";
static wchar_t g_gameEventName[256]     = L"";
static wchar_t g_revealEventName[256]   = L"";
static wchar_t g_logPath[MAX_PATH]      = L"";

static std::atomic<bool> g_cloakMode{ false };
static std::atomic<bool> g_gameStarted{ false };
static std::atomic<bool> g_revealed{ false };

static thread_local bool t_inHook = false;

struct ScopedHookGuard
{
    bool prev;
    ScopedHookGuard() : prev(t_inHook) { t_inHook = true; }
    ~ScopedHookGuard() { t_inHook = prev; }
};

struct TrackedWnd
{
    HWND     hwnd;
    LONG_PTR origExStyle;
    bool     hasOrigExStyle;
    bool     shownBeforeGame;
    bool     exemptOverlay;
};

struct SavedTrayIcon
{
    bool            valid;
    NOTIFYICONDATAW nid;
};

static constexpr int kMaxTrackedWnds = 64;
static constexpr int kMaxTrayIcons   = 4;
static TrackedWnd    g_tracked[kMaxTrackedWnds] = {};
static SavedTrayIcon g_trayIcons[kMaxTrayIcons] = {};

// ---------------------------------------------------------------------------------------------------
// Minimal diagnostic logging (plain Win32, safe from any thread).
// ---------------------------------------------------------------------------------------------------
static void Log(const char* fmt, ...)
{
    char body[1024];
    va_list ap;
    va_start(ap, fmt);
    _vsnprintf_s(body, sizeof(body), _TRUNCATE, fmt, ap);
    va_end(ap);

    SYSTEMTIME st;
    GetLocalTime(&st);
    char line[1200];
    int n = _snprintf_s(line, sizeof(line), _TRUNCATE,
                        "%02d:%02d:%02d.%03d [pid %lu] %s\r\n",
                        st.wHour, st.wMinute, st.wSecond, st.wMilliseconds,
                        GetCurrentProcessId(), body);
    if (n <= 0) return;

    HANDLE h = CreateFileW(g_logPath[0] ? g_logPath : L"PwAutoClick.log",
                           FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                           OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    DWORD written = 0;
    WriteFile(h, line, (DWORD)n, &written, nullptr);
    CloseHandle(h);
}

static bool WStrEqualI(const wchar_t* a, const wchar_t* b)
{
    if (!a || !b) return false;
    return CompareStringOrdinal(a, -1, b, -1, TRUE) == CSTR_EQUAL;
}

static bool IsSystemCoreDllName(const wchar_t* baseName, size_t charLen)
{
    if (!baseName || charLen == 0) return false;
    static const wchar_t* kSkip[] = {
        L"ntdll.dll", L"kernel32.dll", L"kernelbase.dll", L"user32.dll",
        L"gdi32.dll", L"gdi32full.dll", L"win32u.dll", L"dwmapi.dll",
        L"shell32.dll", L"advapi32.dll", L"ucrtbase.dll", L"msvcrt.dll",
        L"combase.dll", L"rpcrt4.dll", L"sechost.dll", L"imm32.dll",
        L"uxtheme.dll", L"msctf.dll", L"ole32.dll", L"oleaut32.dll",
        L"shlwapi.dll", L"shcore.dll", L"cfgmgr32.dll", L"bcrypt.dll",
        L"crypt32.dll", L"ws2_32.dll", L"dxgi.dll", L"d3d11.dll"
    };
    for (const wchar_t* s : kSkip)
    {
        if (wcslen(s) == charLen &&
            CompareStringOrdinal(baseName, (int)charLen, s, (int)charLen, TRUE) == CSTR_EQUAL)
            return true;
    }
    return false;
}

// ---------------------------------------------------------------------------------------------------
// Tracked-window helpers (caller holds g_wndLock for *Locked functions).
// ---------------------------------------------------------------------------------------------------
static TrackedWnd* FindTrackedLocked(HWND hwnd)
{
    for (int i = 0; i < kMaxTrackedWnds; ++i)
    {
        if (g_tracked[i].hwnd == hwnd) return &g_tracked[i];
    }
    return nullptr;
}

static TrackedWnd* FindOrAllocTrackedLocked(HWND hwnd)
{
    if (TrackedWnd* existing = FindTrackedLocked(hwnd)) return existing;
    int deadSlot = -1;
    for (int i = 0; i < kMaxTrackedWnds; ++i)
    {
        if (g_tracked[i].hwnd == nullptr)
        {
            g_tracked[i] = TrackedWnd{ hwnd, 0, false, false, false };
            return &g_tracked[i];
        }
        if (deadSlot < 0 && !IsWindow(g_tracked[i].hwnd))
            deadSlot = i;
    }
    if (deadSlot >= 0)
    {
        g_tracked[deadSlot] = TrackedWnd{ hwnd, 0, false, false, false };
        return &g_tracked[deadSlot];
    }
    return nullptr;
}

static bool IsExternalProcessHwnd(HWND hwnd)
{
    if (!hwnd || hwnd == HWND_MESSAGE) return false;
    if (hwnd == GetDesktopWindow()) return false;
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    return pid != 0 && pid != GetCurrentProcessId();
}

static LONG_PTR MakeCloakedExStyle(LONG_PTR origEx)
{
    return (origEx & ~static_cast<LONG_PTR>(WS_EX_APPWINDOW)) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
}

static void CallOrigSetWindowExStyle(HWND hwnd, LONG_PTR exStyle)
{
#ifdef _WIN64
    if (g_origSetWindowLongPtrW)
        g_origSetWindowLongPtrW(hwnd, GWL_EXSTYLE, exStyle);
    else if (g_origSetWindowLongW)
        g_origSetWindowLongW(hwnd, GWL_EXSTYLE, static_cast<LONG>(exStyle));
#else
    if (g_origSetWindowLongW)
        g_origSetWindowLongW(hwnd, GWL_EXSTYLE, static_cast<LONG>(exStyle));
#endif
}

static void UncloakSingleHwnd(HWND hwnd)
{
    if (!hwnd || !IsWindow(hwnd)) return;

    bool hasOrig = false;
    LONG_PTR origEx = 0;
    AcquireSRWLockShared(&g_wndLock);
    if (TrackedWnd* e = FindTrackedLocked(hwnd))
    {
        hasOrig = e->hasOrigExStyle;
        origEx  = e->origExStyle;
    }
    ReleaseSRWLockShared(&g_wndLock);

    ScopedHookGuard guard;
    if (hasOrig)
        CallOrigSetWindowExStyle(hwnd, origEx);

    BOOL cloakVal = FALSE;
    DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, &cloakVal, sizeof(cloakVal));

    if (g_origSetWindowPos)
        g_origSetWindowPos(hwnd, nullptr, 0, 0, 0, 0,
                           SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
}

static void MarkExemptOverlayAndUncloak(HWND hwnd, bool alsoMarkGameStarted)
{
    if (!hwnd) return;
    if (alsoMarkGameStarted)
        g_gameStarted.store(true, std::memory_order_release);

    AcquireSRWLockExclusive(&g_wndLock);
    if (TrackedWnd* e = FindOrAllocTrackedLocked(hwnd))
        e->exemptOverlay = true;
    ReleaseSRWLockExclusive(&g_wndLock);

    UncloakSingleHwnd(hwnd);
}

// Determines whether a desktop window should currently be cloaked under Ghost mode.
static bool ShouldCloakWindow(HWND hwnd, bool isBeingShown)
{
    if (!g_cloakMode.load(std::memory_order_acquire) || g_revealed.load(std::memory_order_acquire))
        return false;
    if (!hwnd || !IsWindow(hwnd))
        return false;

    // Exclude child windows (check if parent belongs to an external game process).
    LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_STYLE);
    if ((style & WS_CHILD) != 0)
    {
        if (IsExternalProcessHwnd(GetParent(hwnd)))
            MarkExemptOverlayAndUncloak(hwnd, true);
        return false;
    }

    // Exclude HWND_MESSAGE internal message-only windows (Qt event pump, clipboard, COM).
    if (GetAncestor(hwnd, GA_PARENT) != GetDesktopWindow())
        return false;

    // Exclude windows owned by an external process (e.g., QGameCoverWnd owned by hGameWnd).
    HWND owner = GetWindow(hwnd, GW_OWNER);
    if (owner && IsExternalProcessHwnd(owner))
    {
        MarkExemptOverlayAndUncloak(hwnd, true);
        return false;
    }

    bool gameStarted = g_gameStarted.load(std::memory_order_acquire);
    bool shouldUncloakExempt = false;
    bool result = false;

    AcquireSRWLockExclusive(&g_wndLock);
    TrackedWnd* e = FindOrAllocTrackedLocked(hwnd);
    if (e)
    {
        if (e->exemptOverlay)
        {
            result = false;
        }
        else if (!gameStarted)
        {
            if (isBeingShown)
                e->shownBeforeGame = true;
            result = true;
        }
        else
        {
            // After game starts: keep launcher's MainWindow (and popups owned by it) cloaked,
            // while exempting any window shown for the first time now (QGameCoverWnd popup overlay).
            bool ownerShownBeforeGame = false;
            if (owner)
            {
                if (TrackedWnd* oe = FindTrackedLocked(owner))
                    ownerShownBeforeGame = oe->shownBeforeGame;
            }
            if (e->shownBeforeGame || ownerShownBeforeGame)
            {
                result = true;
            }
            else if (isBeingShown)
            {
                e->exemptOverlay = true;
                shouldUncloakExempt = true;
                result = false;
            }
            else
            {
                result = false;
            }
        }
    }
    ReleaseSRWLockExclusive(&g_wndLock);

    if (shouldUncloakExempt)
        UncloakSingleHwnd(hwnd);

    return result;
}

static void CloakHwnd(HWND hwnd, bool markShownBeforeGame)
{
    if (!hwnd || !IsWindow(hwnd)) return;

    LONG_PTR curEx = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
    LONG_PTR desiredEx = 0;

    AcquireSRWLockExclusive(&g_wndLock);
    if (TrackedWnd* e = FindOrAllocTrackedLocked(hwnd))
    {
        if (markShownBeforeGame && !g_gameStarted.load(std::memory_order_acquire))
            e->shownBeforeGame = true;
        if (!e->hasOrigExStyle)
        {
            e->origExStyle = curEx;
            e->hasOrigExStyle = true;
        }
        desiredEx = MakeCloakedExStyle(e->origExStyle);
    }
    else
    {
        desiredEx = MakeCloakedExStyle(curEx);
    }
    ReleaseSRWLockExclusive(&g_wndLock);

    ScopedHookGuard guard;
    if (curEx != desiredEx)
        CallOrigSetWindowExStyle(hwnd, desiredEx);

    BOOL cloakVal = TRUE;
    DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, &cloakVal, sizeof(cloakVal));
}

static void RecordOrigExStyleAndCloak(HWND hwnd, LONG_PTR origExPassed, bool hadVisibleBit)
{
    AcquireSRWLockExclusive(&g_wndLock);
    if (TrackedWnd* e = FindOrAllocTrackedLocked(hwnd))
    {
        e->origExStyle = origExPassed;
        e->hasOrigExStyle = true;
        if (hadVisibleBit && !g_gameStarted.load(std::memory_order_acquire))
            e->shownBeforeGame = true;
    }
    ReleaseSRWLockExclusive(&g_wndLock);

    ScopedHookGuard guard;
    LONG_PTR desiredEx = MakeCloakedExStyle(origExPassed);
    if (GetWindowLongPtrW(hwnd, GWL_EXSTYLE) != desiredEx)
        CallOrigSetWindowExStyle(hwnd, desiredEx);

    BOOL cloakVal = TRUE;
    DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, &cloakVal, sizeof(cloakVal));
}

// Forward declaration for RevealAllWindows -> ForegroundMainWindow.
static void ForegroundMainWindow();

static void RevealAllWindows()
{
    if (g_revealed.exchange(true, std::memory_order_acq_rel))
        return;

    TrackedWnd trackedCopy[kMaxTrackedWnds];
    SavedTrayIcon trayCopy[kMaxTrayIcons];

    AcquireSRWLockShared(&g_wndLock);
    memcpy(trackedCopy, g_tracked, sizeof(trackedCopy));
    memcpy(trayCopy, g_trayIcons, sizeof(trayCopy));
    ReleaseSRWLockShared(&g_wndLock);

    int uncloakedCount = 0;
    {
        ScopedHookGuard guard;
        for (int i = 0; i < kMaxTrackedWnds; ++i)
        {
            const TrackedWnd& w = trackedCopy[i];
            if (!w.hwnd || w.exemptOverlay || !IsWindow(w.hwnd)) continue;

            if (w.hasOrigExStyle)
                CallOrigSetWindowExStyle(w.hwnd, w.origExStyle);

            BOOL cloakVal = FALSE;
            DwmSetWindowAttribute(w.hwnd, DWMWA_CLOAK, &cloakVal, sizeof(cloakVal));

            if (g_origSetWindowPos)
                g_origSetWindowPos(w.hwnd, nullptr, 0, 0, 0, 0,
                                   SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

            if (w.shownBeforeGame && g_origShowWindow)
                g_origShowWindow(w.hwnd, SW_SHOWNORMAL);

            ++uncloakedCount;
        }

        if (g_origShellNotifyIconW)
        {
            for (int i = 0; i < kMaxTrayIcons; ++i)
            {
                if (!trayCopy[i].valid) continue;
                if (trayCopy[i].nid.hWnd && IsWindow(trayCopy[i].nid.hWnd))
                    g_origShellNotifyIconW(NIM_ADD, &trayCopy[i].nid);
            }
        }
    }

    Log("RevealAllWindows: uncloaked %d window(s)", uncloakedCount);
    ForegroundMainWindow();
}

// ---------------------------------------------------------------------------------------------------
// Qt5Qml / QmGUI hooks: capture BackgroudStageScheduler QObject*.
// ---------------------------------------------------------------------------------------------------
static void TryResolveQtSymbolsImmediate();

static void TryCaptureContextObject(const void* qstringRef, void* qobject)
{
    __try
    {
        if (!g_utf16 || (!g_origSetCtx && !g_origQmlViewSetCtx))
            TryResolveQtSymbolsImmediate();

        if (!g_targetObj.load(std::memory_order_acquire) && g_utf16 && qstringRef)
        {
            const wchar_t* name = g_utf16(qstringRef);
            if (WStrEqualI(name, g_objName))
            {
                g_targetObj.store(qobject, std::memory_order_release);
                Log("captured context object '%ls' = %p", g_objName, qobject);
            }
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
}

#ifdef _WIN64
static void Hooked_SetContextProperty(void* qmlContextThis, const void* qstringRef, void* qobject)
{
    TryCaptureContextObject(qstringRef, qobject);
    if (g_origSetCtx)
        g_origSetCtx(qmlContextThis, qstringRef, qobject);
}

static void Hooked_QmlViewSetContextProperty(void* qmlViewThis, const void* qstringRef, void* qobject)
{
    TryCaptureContextObject(qstringRef, qobject);
    if (g_origQmlViewSetCtx)
        g_origQmlViewSetCtx(qmlViewThis, qstringRef, qobject);
}
#else
// On 32-bit x86 MSVC, non-static member functions use __thiscall (ECX = this, callee cleans stack).
// Matching __thiscall with a standalone function uses __fastcall (ECX = this, EDX = unused dummy).
static void __fastcall Hooked_SetContextProperty(void* qmlContextThis, void*, const void* qstringRef, void* qobject)
{
    TryCaptureContextObject(qstringRef, qobject);
    if (g_origSetCtx)
        g_origSetCtx(qmlContextThis, qstringRef, qobject);
}

static void __fastcall Hooked_QmlViewSetContextProperty(void* qmlViewThis, void*, const void* qstringRef, void* qobject)
{
    TryCaptureContextObject(qstringRef, qobject);
    if (g_origQmlViewSetCtx)
        g_origQmlViewSetCtx(qmlViewThis, qstringRef, qobject);
}
#endif

// ---------------------------------------------------------------------------------------------------
// Win32 windowing & tray IAT hooks (Ghost Mode).
// ---------------------------------------------------------------------------------------------------
static HWND WINAPI Hooked_CreateWindowExW(
    DWORD dwExStyle, LPCWSTR lpClassName, LPCWSTR lpWindowName, DWORD dwStyle,
    int X, int Y, int nWidth, int nHeight,
    HWND hWndParent, HMENU hMenu, HINSTANCE hInstance, LPVOID lpParam)
{
    if (t_inHook || !g_cloakMode.load(std::memory_order_acquire) || g_revealed.load(std::memory_order_acquire))
    {
        return g_origCreateWindowExW(dwExStyle, lpClassName, lpWindowName, dwStyle,
                                     X, Y, nWidth, nHeight, hWndParent, hMenu, hInstance, lpParam);
    }

    bool preCloakCandidate = false;
    DWORD origExPassed = dwExStyle;
    bool hadVisibleBit = (dwStyle & WS_VISIBLE) != 0;

    if ((dwStyle & WS_CHILD) == 0 && hWndParent != HWND_MESSAGE &&
        !g_gameStarted.load(std::memory_order_acquire) && !IsExternalProcessHwnd(hWndParent))
    {
        preCloakCandidate = true;
        dwExStyle = static_cast<DWORD>(MakeCloakedExStyle(static_cast<LONG_PTR>(dwExStyle)));
        if (hadVisibleBit)
            dwStyle &= ~WS_VISIBLE; // Defer WS_VISIBLE until after DWMWA_CLOAK = 1
    }

    HWND hwnd = nullptr;
    {
        ScopedHookGuard guard;
        hwnd = g_origCreateWindowExW(dwExStyle, lpClassName, lpWindowName, dwStyle,
                                     X, Y, nWidth, nHeight, hWndParent, hMenu, hInstance, lpParam);
    }

    if (hwnd && preCloakCandidate)
    {
        if (GetAncestor(hwnd, GA_PARENT) == GetDesktopWindow())
        {
            RecordOrigExStyleAndCloak(hwnd, static_cast<LONG_PTR>(origExPassed), hadVisibleBit);
            if (hadVisibleBit && g_origShowWindow)
            {
                ScopedHookGuard guard;
                g_origShowWindow(hwnd, SW_SHOWNOACTIVATE);
            }
        }
    }

    return hwnd;
}

#ifdef _WIN64
static LONG_PTR WINAPI Hooked_SetWindowLongPtrW(HWND hwnd, int nIndex, LONG_PTR dwNewLong)
{
    if (t_inHook)
        return g_origSetWindowLongPtrW(hwnd, nIndex, dwNewLong);

    if (nIndex == GWLP_HWNDPARENT && dwNewLong != 0 && IsExternalProcessHwnd(reinterpret_cast<HWND>(dwNewLong)))
    {
        MarkExemptOverlayAndUncloak(hwnd, true);
        return g_origSetWindowLongPtrW(hwnd, nIndex, dwNewLong);
    }

    if (nIndex == GWL_EXSTYLE && ShouldCloakWindow(hwnd, false))
    {
        AcquireSRWLockExclusive(&g_wndLock);
        if (TrackedWnd* e = FindOrAllocTrackedLocked(hwnd))
        {
            e->origExStyle = dwNewLong;
            e->hasOrigExStyle = true;
        }
        ReleaseSRWLockExclusive(&g_wndLock);

        LONG_PTR cloakedEx = MakeCloakedExStyle(dwNewLong);
        ScopedHookGuard guard;
        return g_origSetWindowLongPtrW(hwnd, nIndex, cloakedEx);
    }

    return g_origSetWindowLongPtrW(hwnd, nIndex, dwNewLong);
}
#endif

static LONG WINAPI Hooked_SetWindowLongW(HWND hwnd, int nIndex, LONG dwNewLong)
{
    if (t_inHook)
        return g_origSetWindowLongW(hwnd, nIndex, dwNewLong);

    // On 32-bit x86, SetWindowLongPtrW compiles down to SetWindowLongW with GWLP_HWNDPARENT (-8).
    if (nIndex == GWLP_HWNDPARENT && dwNewLong != 0 &&
        IsExternalProcessHwnd(reinterpret_cast<HWND>(static_cast<INT_PTR>(dwNewLong))))
    {
        MarkExemptOverlayAndUncloak(hwnd, true);
        return g_origSetWindowLongW(hwnd, nIndex, dwNewLong);
    }

    if (nIndex == GWL_EXSTYLE && ShouldCloakWindow(hwnd, false))
    {
        AcquireSRWLockExclusive(&g_wndLock);
        if (TrackedWnd* e = FindOrAllocTrackedLocked(hwnd))
        {
            e->origExStyle = static_cast<LONG_PTR>(static_cast<DWORD>(dwNewLong));
            e->hasOrigExStyle = true;
        }
        ReleaseSRWLockExclusive(&g_wndLock);

        LONG cloakedEx = static_cast<LONG>(MakeCloakedExStyle(static_cast<LONG_PTR>(static_cast<DWORD>(dwNewLong))));
        ScopedHookGuard guard;
        return g_origSetWindowLongW(hwnd, nIndex, cloakedEx);
    }

    return g_origSetWindowLongW(hwnd, nIndex, dwNewLong);
}

static BOOL WINAPI Hooked_ShowWindow(HWND hwnd, int nCmdShow)
{
    if (t_inHook)
        return g_origShowWindow(hwnd, nCmdShow);

    if (nCmdShow != SW_HIDE && ShouldCloakWindow(hwnd, true))
    {
        CloakHwnd(hwnd, true);
        switch (nCmdShow)
        {
            case SW_SHOWNORMAL:
            case SW_SHOW:
            case SW_RESTORE:
            case SW_SHOWDEFAULT:
            case SW_SHOWMAXIMIZED:
            case SW_SHOWMINIMIZED:
            case SW_MINIMIZE:
                nCmdShow = SW_SHOWNOACTIVATE;
                break;
            default:
                break;
        }
    }

    ScopedHookGuard guard;
    return g_origShowWindow(hwnd, nCmdShow);
}

static BOOL WINAPI Hooked_SetWindowPos(HWND hwnd, HWND hWndInsertAfter, int X, int Y, int cx, int cy, UINT uFlags)
{
    if (t_inHook)
        return g_origSetWindowPos(hwnd, hWndInsertAfter, X, Y, cx, cy, uFlags);

    bool isShowing = (uFlags & SWP_SHOWWINDOW) != 0;
    if (ShouldCloakWindow(hwnd, isShowing))
    {
        CloakHwnd(hwnd, isShowing);
        uFlags |= SWP_NOACTIVATE;
        if (hWndInsertAfter == HWND_TOPMOST || hWndInsertAfter == HWND_TOP)
        {
            hWndInsertAfter = HWND_NOTOPMOST;
            uFlags |= SWP_NOZORDER;
        }
    }

    ScopedHookGuard guard;
    return g_origSetWindowPos(hwnd, hWndInsertAfter, X, Y, cx, cy, uFlags);
}

static BOOL WINAPI Hooked_SetWindowPlacement(HWND hwnd, const WINDOWPLACEMENT* lpwndpl)
{
    if (t_inHook || !lpwndpl)
        return g_origSetWindowPlacement(hwnd, lpwndpl);

    if (ShouldCloakWindow(hwnd, lpwndpl->showCmd != SW_HIDE))
    {
        CloakHwnd(hwnd, lpwndpl->showCmd != SW_HIDE);
        WINDOWPLACEMENT copy = *lpwndpl;
        if (copy.showCmd != SW_HIDE)
            copy.showCmd = SW_SHOWNOACTIVATE;
        ScopedHookGuard guard;
        return g_origSetWindowPlacement(hwnd, &copy);
    }

    return g_origSetWindowPlacement(hwnd, lpwndpl);
}

static BOOL WINAPI Hooked_SetForegroundWindow(HWND hwnd)
{
    if (t_inHook)
        return g_origSetForegroundWindow(hwnd);
    if (ShouldCloakWindow(hwnd, false))
        return TRUE;
    return g_origSetForegroundWindow(hwnd);
}

static VOID WINAPI Hooked_SwitchToThisWindow(HWND hwnd, BOOL fUnknown)
{
    if (t_inHook)
    {
        g_origSwitchToThisWindow(hwnd, fUnknown);
        return;
    }
    if (ShouldCloakWindow(hwnd, false))
        return;
    g_origSwitchToThisWindow(hwnd, fUnknown);
}

static BOOL WINAPI Hooked_FlashWindow(HWND hwnd, BOOL bInvert)
{
    if (t_inHook)
        return g_origFlashWindow(hwnd, bInvert);
    if (ShouldCloakWindow(hwnd, false))
        return FALSE;
    return g_origFlashWindow(hwnd, bInvert);
}

static BOOL WINAPI Hooked_FlashWindowEx(PFLASHWINFO pfwi)
{
    if (t_inHook || !pfwi)
        return g_origFlashWindowEx(pfwi);
    if (ShouldCloakWindow(pfwi->hwnd, false))
        return FALSE;
    return g_origFlashWindowEx(pfwi);
}

static HWND WINAPI Hooked_SetParent(HWND hWndChild, HWND hWndNewParent)
{
    if (!t_inHook && hWndNewParent && IsExternalProcessHwnd(hWndNewParent))
    {
        Log("SetParent(%p, external %p): exempting in-game overlay window", hWndChild, hWndNewParent);
        MarkExemptOverlayAndUncloak(hWndChild, true);
    }
    return g_origSetParent(hWndChild, hWndNewParent);
}

static int WINAPI Hooked_MessageBoxW(HWND hWnd, LPCWSTR lpText, LPCWSTR lpCaption, UINT uType)
{
    if (!t_inHook && g_cloakMode.load(std::memory_order_acquire) && !g_revealed.load(std::memory_order_acquire))
    {
        Log("MessageBoxW intercepted while cloaked; auto-revealing launcher");
        RevealAllWindows();
    }
    return g_origMessageBoxW(hWnd, lpText, lpCaption, uType);
}

static BOOL WINAPI Hooked_ShellNotifyIconW(DWORD dwMessage, PNOTIFYICONDATAW lpData)
{
    if (t_inHook || !lpData || !g_cloakMode.load(std::memory_order_acquire) || g_revealed.load(std::memory_order_acquire))
        return g_origShellNotifyIconW(dwMessage, lpData);

    AcquireSRWLockExclusive(&g_wndLock);
    if (dwMessage == NIM_ADD || dwMessage == NIM_MODIFY)
    {
        int slot = -1;
        for (int i = 0; i < kMaxTrayIcons; ++i)
        {
            if (g_trayIcons[i].valid &&
                g_trayIcons[i].nid.hWnd == lpData->hWnd &&
                g_trayIcons[i].nid.uID  == lpData->uID)
            {
                slot = i;
                break;
            }
            if (slot < 0 && !g_trayIcons[i].valid)
                slot = i;
        }
        if (slot >= 0)
        {
            g_trayIcons[slot].valid = true;
            memset(&g_trayIcons[slot].nid, 0, sizeof(NOTIFYICONDATAW));
            DWORD copySize = lpData->cbSize;
            if (copySize == 0 || copySize > sizeof(NOTIFYICONDATAW))
                copySize = sizeof(NOTIFYICONDATAW);
            memcpy(&g_trayIcons[slot].nid, lpData, copySize);
            g_trayIcons[slot].nid.cbSize = copySize;
        }
    }
    else if (dwMessage == NIM_DELETE)
    {
        for (int i = 0; i < kMaxTrayIcons; ++i)
        {
            if (g_trayIcons[i].valid &&
                g_trayIcons[i].nid.hWnd == lpData->hWnd &&
                g_trayIcons[i].nid.uID  == lpData->uID)
            {
                g_trayIcons[i].valid = false;
            }
        }
    }
    ReleaseSRWLockExclusive(&g_wndLock);
    return TRUE;
}

// ---------------------------------------------------------------------------------------------------
// IAT patching machinery (thread-safe via g_hookLock, idempotent).
// ---------------------------------------------------------------------------------------------------
static bool PatchIatSlot(IMAGE_THUNK_DATA* addrThunk, void* hook)
{
    if (reinterpret_cast<void*>(static_cast<uintptr_t>(addrThunk->u1.Function)) == hook)
        return true;

    DWORD oldProt = 0;
    if (!VirtualProtect(&addrThunk->u1.Function, sizeof(void*), PAGE_READWRITE, &oldProt))
        return false;
    addrThunk->u1.Function = static_cast<decltype(addrThunk->u1.Function)>(reinterpret_cast<uintptr_t>(hook));
    VirtualProtect(&addrThunk->u1.Function, sizeof(void*), oldProt, &oldProt);
    return true;
}

struct IatHookSpec
{
    const char* dllName;
    const char* funcName;
    void*       origAddr;
    void*       hookAddr;
};

static int HookIatSpecsInModule(HMODULE hModule, const IatHookSpec* specs, int specCount)
{
    if (!hModule || hModule == g_selfModule || !specs || specCount <= 0)
        return 0;

    int hookedCount = 0;
    AcquireSRWLockExclusive(&g_hookLock);
    __try
    {
        auto base = reinterpret_cast<BYTE*>(hModule);
        auto dos  = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
        if (dos->e_magic != IMAGE_DOS_SIGNATURE) __leave;
        auto nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
        if (nt->Signature != IMAGE_NT_SIGNATURE) __leave;

        DWORD impRva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
        if (!impRva) __leave;

        for (auto imp = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + impRva); imp->Name; ++imp)
        {
            const char* modName = reinterpret_cast<const char*>(base + imp->Name);

            bool anyMatch = false;
            for (int s = 0; s < specCount; ++s)
            {
                if (_stricmp(modName, specs[s].dllName) == 0) { anyMatch = true; break; }
            }
            if (!anyMatch) continue;

            auto addrThunk = reinterpret_cast<IMAGE_THUNK_DATA*>(base + imp->FirstThunk);
            if (imp->OriginalFirstThunk)
            {
                auto nameThunk = reinterpret_cast<IMAGE_THUNK_DATA*>(base + imp->OriginalFirstThunk);
                for (; nameThunk->u1.AddressOfData; ++nameThunk, ++addrThunk)
                {
                    if (nameThunk->u1.Ordinal & IMAGE_ORDINAL_FLAG) continue;
                    auto ibn = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + nameThunk->u1.AddressOfData);
                    const char* impFunc = reinterpret_cast<const char*>(ibn->Name);

                    for (int s = 0; s < specCount; ++s)
                    {
                        if (_stricmp(modName, specs[s].dllName) != 0) continue;
                        if (strcmp(impFunc, specs[s].funcName) != 0) continue;
                        if (PatchIatSlot(addrThunk, specs[s].hookAddr))
                            ++hookedCount;
                        break;
                    }
                }
            }
            else
            {
                for (; addrThunk->u1.Function; ++addrThunk)
                {
                    void* cur = reinterpret_cast<void*>(static_cast<uintptr_t>(addrThunk->u1.Function));
                    for (int s = 0; s < specCount; ++s)
                    {
                        if (!specs[s].origAddr || cur != specs[s].origAddr) continue;
                        if (_stricmp(modName, specs[s].dllName) != 0) continue;
                        if (PatchIatSlot(addrThunk, specs[s].hookAddr))
                            ++hookedCount;
                        break;
                    }
                }
            }
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
    }
    ReleaseSRWLockExclusive(&g_hookLock);
    return hookedCount;
}

static int HookQmlInModule(HMODULE hModule)
{
    IatHookSpec specs[2]{
        {
            "Qt5Qml.dll",
            kSym_setContextProperty,
            reinterpret_cast<void*>(g_origSetCtx),
            reinterpret_cast<void*>(&Hooked_SetContextProperty)
        },
        {
            "QmGUI.dll",
            kSym_qmlViewSetContextProperty,
            reinterpret_cast<void*>(g_origQmlViewSetCtx),
            reinterpret_cast<void*>(&Hooked_QmlViewSetContextProperty)
        }
    };
    return HookIatSpecsInModule(hModule, specs, 2);
}

static int HookWindowingInModule(HMODULE hModule)
{
    if (!g_cloakMode.load(std::memory_order_acquire) || g_revealed.load(std::memory_order_acquire))
        return 0;

    IatHookSpec specs[13];
    int n = 0;
    auto add = [&](const char* dll, const char* fn, void* orig, void* hook)
    {
        if (orig && hook) specs[n++] = IatHookSpec{ dll, fn, orig, hook };
    };

    add("user32.dll",  "CreateWindowExW",    reinterpret_cast<void*>(g_origCreateWindowExW),    reinterpret_cast<void*>(&Hooked_CreateWindowExW));
    add("user32.dll",  "ShowWindow",         reinterpret_cast<void*>(g_origShowWindow),         reinterpret_cast<void*>(&Hooked_ShowWindow));
    add("user32.dll",  "SetWindowPos",       reinterpret_cast<void*>(g_origSetWindowPos),       reinterpret_cast<void*>(&Hooked_SetWindowPos));
    add("user32.dll",  "SetWindowPlacement", reinterpret_cast<void*>(g_origSetWindowPlacement), reinterpret_cast<void*>(&Hooked_SetWindowPlacement));
#ifdef _WIN64
    add("user32.dll",  "SetWindowLongPtrW",  reinterpret_cast<void*>(g_origSetWindowLongPtrW),  reinterpret_cast<void*>(&Hooked_SetWindowLongPtrW));
#endif
    add("user32.dll",  "SetWindowLongW",     reinterpret_cast<void*>(g_origSetWindowLongW),     reinterpret_cast<void*>(&Hooked_SetWindowLongW));
    add("user32.dll",  "SetForegroundWindow",reinterpret_cast<void*>(g_origSetForegroundWindow),reinterpret_cast<void*>(&Hooked_SetForegroundWindow));
    add("user32.dll",  "SwitchToThisWindow", reinterpret_cast<void*>(g_origSwitchToThisWindow), reinterpret_cast<void*>(&Hooked_SwitchToThisWindow));
    add("user32.dll",  "FlashWindow",        reinterpret_cast<void*>(g_origFlashWindow),        reinterpret_cast<void*>(&Hooked_FlashWindow));
    add("user32.dll",  "FlashWindowEx",      reinterpret_cast<void*>(g_origFlashWindowEx),      reinterpret_cast<void*>(&Hooked_FlashWindowEx));
    add("user32.dll",  "SetParent",          reinterpret_cast<void*>(g_origSetParent),          reinterpret_cast<void*>(&Hooked_SetParent));
    add("user32.dll",  "MessageBoxW",        reinterpret_cast<void*>(g_origMessageBoxW),        reinterpret_cast<void*>(&Hooked_MessageBoxW));
    add("shell32.dll", "Shell_NotifyIconW",  reinterpret_cast<void*>(g_origShellNotifyIconW),   reinterpret_cast<void*>(&Hooked_ShellNotifyIconW));

    return HookIatSpecsInModule(hModule, specs, n);
}

// ---------------------------------------------------------------------------------------------------
// ntdll DLL-load notification callback (catches qwindows.dll BEFORE Qt creates any window/tray).
// ---------------------------------------------------------------------------------------------------
static VOID CALLBACK OnDllNotification(ULONG reason, const PW_LDR_DLL_NOTIFICATION_DATA* data, PVOID)
{
    if (reason != kLdrDllNotificationReasonLoaded || !data || !data->Loaded.DllBase)
        return;

    auto hMod = reinterpret_cast<HMODULE>(data->Loaded.DllBase);
    if (hMod == g_selfModule)
        return;

    const PW_UNICODE_STRING* base = data->Loaded.BaseDllName;
    const wchar_t* baseBuf = (base && base->Buffer) ? base->Buffer : nullptr;
    size_t baseChars = (base && base->Buffer) ? (base->Length / sizeof(wchar_t)) : 0;

    if (baseBuf && IsSystemCoreDllName(baseBuf, baseChars))
        return;

    if (!g_utf16 || !g_invoke || !g_origSetCtx)
        TryResolveQtSymbolsImmediate();

    int qmlHooks = HookQmlInModule(hMod);
    int winHooks = HookWindowingInModule(hMod);
    if (qmlHooks > 0 || winHooks > 0)
    {
        wchar_t nameCopy[128] = L"<unknown>";
        if (baseBuf && baseChars > 0)
        {
            size_t copyLen = baseChars < 127 ? baseChars : 127;
            wcsncpy_s(nameCopy, baseBuf, copyLen);
            nameCopy[copyLen] = L'\0';
        }
        Log("LdrDllNotification hooked '%ls' (qml=%d, win=%d)", nameCopy, qmlHooks, winHooks);
    }
}

static void RegisterDllNotifications()
{
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    if (!ntdll) return;
    auto regFn = reinterpret_cast<LdrRegisterDllNotificationFn>(
        GetProcAddress(ntdll, "LdrRegisterDllNotification"));
    if (!regFn) return;

    LONG st = regFn(0, &OnDllNotification, nullptr, &g_dllNotifyCookie);
    if (st != 0)
        g_dllNotifyCookie = nullptr;
}

// ---------------------------------------------------------------------------------------------------
// Symbol resolution & configuration.
// ---------------------------------------------------------------------------------------------------
static void ResolveConfigFromEnv()
{
    wchar_t buf[256];
    DWORD n = GetEnvironmentVariableW(L"PWAC_OBJ", buf, 256);
    if (n > 0 && n < 128) wcscpy_s(g_objName, buf);

    wchar_t mbuf[256];
    n = GetEnvironmentVariableW(L"PWAC_METHOD", mbuf, 256);
    if (n > 0 && n < 128)
        WideCharToMultiByte(CP_ACP, 0, mbuf, -1, g_method, sizeof(g_method), nullptr, nullptr);

    n = GetEnvironmentVariableW(L"PWAC_EVENT", g_eventName, 256);
    if (n == 0 || n >= 256)
        _snwprintf_s(g_eventName, _countof(g_eventName), _TRUNCATE, L"Local\\PwAutoClick_%lu",
                     GetCurrentProcessId());

    n = GetEnvironmentVariableW(L"PWAC_LOADED_EVENT", g_loadedEventName, 256);
    if (n == 0 || n >= 256) g_loadedEventName[0] = L'\0';

    n = GetEnvironmentVariableW(L"PWAC_GAME_STARTED_EVENT", g_gameEventName, 256);
    if (n == 0 || n >= 256) g_gameEventName[0] = L'\0';

    n = GetEnvironmentVariableW(L"PWAC_REVEAL_EVENT", g_revealEventName, 256);
    if (n == 0 || n >= 256) g_revealEventName[0] = L'\0';

    wchar_t cloakBuf[16] = L"";
    n = GetEnvironmentVariableW(L"PWAC_CLOAK", cloakBuf, _countof(cloakBuf));
    g_cloakMode.store(n > 0 && (cloakBuf[0] == L'1' || cloakBuf[0] == L't' || cloakBuf[0] == L'T'),
                      std::memory_order_release);

    n = GetEnvironmentVariableW(L"PWAC_LOG", g_logPath, MAX_PATH);
    if (n == 0 || n >= MAX_PATH)
    {
        wchar_t tmp[MAX_PATH];
        DWORD tn = GetTempPathW(MAX_PATH, tmp);
        if (tn > 0 && tn < MAX_PATH)
            _snwprintf_s(g_logPath, _countof(g_logPath), _TRUNCATE, L"%sPwAutoClick.log", tmp);
    }
}

static void ResolveWin32Originals()
{
    if (HMODULE u32 = GetModuleHandleW(L"user32.dll"))
    {
        g_origCreateWindowExW     = reinterpret_cast<CreateWindowExWFn>(GetProcAddress(u32, "CreateWindowExW"));
        g_origShowWindow          = reinterpret_cast<ShowWindowFn>(GetProcAddress(u32, "ShowWindow"));
        g_origSetWindowPos        = reinterpret_cast<SetWindowPosFn>(GetProcAddress(u32, "SetWindowPos"));
        g_origSetWindowPlacement  = reinterpret_cast<SetWindowPlacementFn>(GetProcAddress(u32, "SetWindowPlacement"));
#ifdef _WIN64
        g_origSetWindowLongPtrW   = reinterpret_cast<SetWindowLongPtrWFn>(GetProcAddress(u32, "SetWindowLongPtrW"));
#endif
        g_origSetWindowLongW      = reinterpret_cast<SetWindowLongWFn>(GetProcAddress(u32, "SetWindowLongW"));
        g_origSetForegroundWindow = reinterpret_cast<SetForegroundWindowFn>(GetProcAddress(u32, "SetForegroundWindow"));
        g_origSwitchToThisWindow  = reinterpret_cast<SwitchToThisWindowFn>(GetProcAddress(u32, "SwitchToThisWindow"));
        g_origFlashWindow         = reinterpret_cast<FlashWindowFn>(GetProcAddress(u32, "FlashWindow"));
        g_origFlashWindowEx       = reinterpret_cast<FlashWindowExFn>(GetProcAddress(u32, "FlashWindowEx"));
        g_origSetParent           = reinterpret_cast<SetParentFn>(GetProcAddress(u32, "SetParent"));
        g_origMessageBoxW         = reinterpret_cast<MessageBoxWFn>(GetProcAddress(u32, "MessageBoxW"));
    }
    if (HMODULE sh32 = GetModuleHandleW(L"shell32.dll"))
    {
        g_origShellNotifyIconW = reinterpret_cast<ShellNotifyIconWFn>(GetProcAddress(sh32, "Shell_NotifyIconW"));
    }
}

static void TryResolveQtSymbolsImmediate()
{
    if (HMODULE core = GetModuleHandleW(L"Qt5Core.dll"))
    {
        if (!g_utf16)  g_utf16  = reinterpret_cast<Utf16Fn>(GetProcAddress(core, kSym_utf16));
        if (!g_invoke) g_invoke = reinterpret_cast<InvokeMethodFn>(GetProcAddress(core, kSym_invokeMethod));
    }
    if (HMODULE qml = GetModuleHandleW(L"Qt5Qml.dll"))
    {
        if (!g_origSetCtx) g_origSetCtx = reinterpret_cast<SetCtxPropFn>(GetProcAddress(qml, kSym_setContextProperty));
    }
    if (HMODULE qmgui = GetModuleHandleW(L"QmGUI.dll"))
    {
        if (!g_origQmlViewSetCtx) g_origQmlViewSetCtx = reinterpret_cast<SetCtxPropFn>(GetProcAddress(qmgui, kSym_qmlViewSetContextProperty));
    }
}

static bool ResolveQtSymbolsWithRetry()
{
    TryResolveQtSymbolsImmediate();
    for (int i = 0; (!g_utf16 || !g_invoke || !g_origSetCtx) && i < 100; ++i)
    {
        Sleep(50);
        TryResolveQtSymbolsImmediate();
    }
    Log("resolved utf16=%p invokeMethod=%p setContextProperty=%p qmlViewSetCtx=%p",
        g_utf16, g_invoke, g_origSetCtx, g_origQmlViewSetCtx);
    return g_utf16 && g_invoke && (g_origSetCtx || g_origQmlViewSetCtx);
}

static void HookAllModulesSweep()
{
    HMODULE mainMod = GetModuleHandleW(nullptr);
    int qmlTotal = HookQmlInModule(mainMod);
    int winTotal = HookWindowingInModule(mainMod);

    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, GetCurrentProcessId());
    if (snap != INVALID_HANDLE_VALUE)
    {
        MODULEENTRY32W me{};
        me.dwSize = sizeof(me);
        if (Module32FirstW(snap, &me))
        {
            do
            {
                if (me.hModule == mainMod || me.hModule == g_selfModule) continue;
                if (IsSystemCoreDllName(me.szModule, wcslen(me.szModule))) continue;
                qmlTotal += HookQmlInModule(me.hModule);
                winTotal += HookWindowingInModule(me.hModule);
            } while (Module32NextW(snap, &me));
        }
        CloseHandle(snap);
    }
    Log("HookAllModulesSweep: qmlSlots=%d winSlots=%d", qmlTotal, winTotal);
}

static BOOL CALLBACK EnumCloakExistingProc(HWND hwnd, LPARAM)
{
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid != GetCurrentProcessId()) return TRUE;
    bool vis = IsWindowVisible(hwnd) != FALSE;
    if (ShouldCloakWindow(hwnd, vis))
        CloakHwnd(hwnd, vis);
    return TRUE;
}

// ---------------------------------------------------------------------------------------------------
// Invoke QMetaObject::invokeMethod(BackgroudStageScheduler, "gameActionBtnClicked", QueuedConnection).
// ---------------------------------------------------------------------------------------------------
static bool InvokeClick()
{
    void* target = g_targetObj.load(std::memory_order_acquire);
    if (!g_invoke || !target) return false;

    const int kQueuedConnection = 2; // Qt::QueuedConnection
#ifdef _WIN64
    struct alignas(16) GA { const void* data; const char* name; } ga[10];
    static_assert(sizeof(GA) == 16, "QGenericArgument must be 16 bytes on x64");
    static_assert(alignof(GA) == 16, "QGenericArgument temporary must be 16-byte aligned on x64");
    memset(ga, 0, sizeof(ga));

    bool ok = g_invoke(target, g_method, kQueuedConnection,
                       &ga[0], &ga[1], &ga[2], &ga[3], &ga[4], &ga[5], &ga[6], &ga[7], &ga[8], &ga[9]);
#else
    QGenArg32 ga{ nullptr, nullptr };
    bool ok = g_invoke(target, g_method, kQueuedConnection,
                       ga, ga, ga, ga, ga, ga, ga, ga, ga, ga);
#endif
    Log("invokeMethod('%s', QueuedConnection) -> %d", g_method, ok ? 1 : 0);
    return ok;
}

// ---------------------------------------------------------------------------------------------------
// Bring the launcher's main window to foreground (used in classic visible mode or after Reveal).
// ---------------------------------------------------------------------------------------------------
struct FindMainWndCtx { DWORD pid; HWND best; long long bestArea; };

static BOOL CALLBACK EnumMainWndProc(HWND hwnd, LPARAM lp)
{
    auto* ctx = reinterpret_cast<FindMainWndCtx*>(lp);
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid != ctx->pid) return TRUE;
    if (!IsWindowVisible(hwnd)) return TRUE;
    if (GetWindow(hwnd, GW_OWNER) != nullptr) return TRUE;
    if (GetWindowLongW(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) return TRUE;

    RECT r{};
    if (!GetWindowRect(hwnd, &r)) return TRUE;
    long long area = static_cast<long long>(r.right - r.left) * (r.bottom - r.top);
    if (area <= 0) return TRUE;
    if (area > ctx->bestArea) { ctx->bestArea = area; ctx->best = hwnd; }
    return TRUE;
}

static HWND FindMainLauncherWindow()
{
    FindMainWndCtx ctx{ GetCurrentProcessId(), nullptr, 0 };
    EnumWindows(&EnumMainWndProc, reinterpret_cast<LPARAM>(&ctx));
    return ctx.best;
}

static void ForegroundMainWindow()
{
    HWND hwnd = FindMainLauncherWindow();
    if (!hwnd)
    {
        Log("foreground activation skipped: main window not found");
        return;
    }

    ScopedHookGuard guard;
    if (IsIconic(hwnd) && g_origShowWindow)
        g_origShowWindow(hwnd, SW_RESTORE);

    DWORD thisThread = GetCurrentThreadId();
    HWND  hFore      = GetForegroundWindow();
    DWORD foreThread = hFore ? GetWindowThreadProcessId(hFore, nullptr) : 0;
    bool  attached   = foreThread && foreThread != thisThread &&
                       AttachThreadInput(thisThread, foreThread, TRUE) != 0;

    BringWindowToTop(hwnd);
    BOOL sfw = g_origSetForegroundWindow ? g_origSetForegroundWindow(hwnd) : SetForegroundWindow(hwnd);

    if (attached) AttachThreadInput(thisThread, foreThread, FALSE);

    for (int i = 0; i < 40 && GetForegroundWindow() != hwnd; ++i) Sleep(25);
    Sleep(150);

    Log("foreground activation: hwnd=%p setForeground=%d foreground=%p",
        hwnd, sfw ? 1 : 0, GetForegroundWindow());
}

static void SignalLoadedEventIfConfigured()
{
    if (!g_loadedEventName[0]) return;
    HANDLE h = OpenEventW(EVENT_MODIFY_STATE, FALSE, g_loadedEventName);
    if (h)
    {
        SetEvent(h);
        CloseHandle(h);
    }
}

// ---------------------------------------------------------------------------------------------------
// Worker thread: finishes module sweep and services Ready / GameStarted / Reveal events.
// ---------------------------------------------------------------------------------------------------
static DWORD WINAPI WorkerThread(LPVOID)
{
    bool cloak = g_cloakMode.load(std::memory_order_acquire);
    Log("PwAutoClick worker start: obj='%ls' method='%s' cloak=%d event='%ls'",
        g_objName, g_method, cloak ? 1 : 0, g_eventName);

    bool qtReady = ResolveQtSymbolsWithRetry();
    HookAllModulesSweep();

    if (cloak && !g_revealed.load(std::memory_order_acquire))
        EnumWindows(&EnumCloakExistingProc, 0);

    // Ensure loaded event is signalled even if pre-main didn't have it or late fallback ran.
    SignalLoadedEventIfConfigured();

    HANDLE hReady  = CreateEventW(nullptr, TRUE, FALSE, g_eventName);
    HANDLE hGame   = g_gameEventName[0]   ? CreateEventW(nullptr, TRUE, FALSE, g_gameEventName)   : nullptr;
    HANDLE hReveal = g_revealEventName[0] ? CreateEventW(nullptr, TRUE, FALSE, g_revealEventName) : nullptr;

    if (!hReady)
    {
        Log("CreateEventW('%ls') failed err=%lu", g_eventName, GetLastError());
        if (hGame)   CloseHandle(hGame);
        if (hReveal) CloseHandle(hReveal);
        return 0;
    }

    bool readyDone  = false;
    bool gameDone   = (hGame == nullptr);
    bool revealDone = (hReveal == nullptr);

    const DWORD deadlineTick = GetTickCount() + 30 * 60 * 1000;

    while (!readyDone || (cloak && (!gameDone || !revealDone)))
    {
        HANDLE waitHandles[3];
        int    waitKinds[3]; // 0 = ready, 1 = game, 2 = reveal
        DWORD  count = 0;

        if (!readyDone)  { waitHandles[count] = hReady;  waitKinds[count] = 0; ++count; }
        if (!gameDone)   { waitHandles[count] = hGame;   waitKinds[count] = 1; ++count; }
        if (!revealDone) { waitHandles[count] = hReveal; waitKinds[count] = 2; ++count; }

        if (count == 0) break;

        DWORD now = GetTickCount();
        DWORD remaining = (static_cast<LONG>(deadlineTick - now) > 0) ? (deadlineTick - now) : 0;
        if (remaining == 0)
        {
            Log("worker wait timeout reached; exiting");
            break;
        }

        DWORD wr = WaitForMultipleObjects(count, waitHandles, FALSE, remaining);
        if (wr < WAIT_OBJECT_0 || wr >= WAIT_OBJECT_0 + count)
        {
            Log("WaitForMultipleObjects ended unexpectedly (wr=%lu err=%lu)", wr, GetLastError());
            break;
        }

        int kind = waitKinds[wr - WAIT_OBJECT_0];
        if (kind == 0)
        {
            readyDone = true;
            Log("ready signal received");

            if (!qtReady)
                qtReady = ResolveQtSymbolsWithRetry();

            for (int i = 0; i < 200 && !g_targetObj.load(std::memory_order_acquire); ++i)
                Sleep(50);

            if (!g_targetObj.load(std::memory_order_acquire))
            {
                Log("ready signalled but context object was never captured; no click");
                if (cloak && !g_revealed.load(std::memory_order_acquire))
                    RevealAllWindows();
            }
            else
            {
                // In classic (non-cloak) mode, activate before click as before. In Ghost mode,
                // skip foreground activation on the happy path; PWAC_REVEAL_EVENT handles conflicts.
                if (!cloak || g_revealed.load(std::memory_order_acquire))
                    ForegroundMainWindow();
                InvokeClick();
            }

            if (!cloak)
                break;
        }
        else if (kind == 1)
        {
            gameDone = true;
            g_gameStarted.store(true, std::memory_order_release);
            Log("game-started signal received; future in-game overlay windows uncloaked");
        }
        else if (kind == 2)
        {
            revealDone = true;
            Log("reveal signal received; uncloaking launcher");
            RevealAllWindows();
        }
    }

    if (hReady)  CloseHandle(hReady);
    if (hGame)   CloseHandle(hGame);
    if (hReveal) CloseHandle(hReveal);
    return 0;
}

// ---------------------------------------------------------------------------------------------------
// DllMain: runs synchronously inside NtTestAlert() before WinMain when injected via QueueUserAPC.
// Strictly loader-lock-safe: zero LoadLibrary, zero CreateToolhelp32Snapshot, zero Sleep.
// ---------------------------------------------------------------------------------------------------
BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_selfModule = hModule;

        ResolveConfigFromEnv();
        ResolveWin32Originals();
        TryResolveQtSymbolsImmediate();

        HMODULE mainMod  = GetModuleHandleW(nullptr);
        HMODULE qmguiMod = GetModuleHandleW(L"QmGUI.dll");
        if (g_cloakMode.load(std::memory_order_acquire))
        {
            RegisterDllNotifications();
            HookWindowingInModule(mainMod);
            if (qmguiMod) HookWindowingInModule(qmguiMod);
        }

        // Hook Qt5Qml::setContextProperty & QmGUI::QmlView::setContextProperty immediately pre-main.
        HookQmlInModule(mainMod);
        if (qmguiMod) HookQmlInModule(qmguiMod);

        // Notify parent immediately that pre-main hooks are active before WinMain runs.
        SignalLoadedEventIfConfigured();

        HANDLE t = CreateThread(nullptr, 0, &WorkerThread, nullptr, 0, nullptr);
        if (!t) return FALSE;
        CloseHandle(t);
    }
    return TRUE;
}
