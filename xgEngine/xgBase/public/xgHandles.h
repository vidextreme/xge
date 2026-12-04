// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgBase.h"

// ABI-stable owning handles for objects that cross DLL boundaries. Each handle carries
// the functions that free or count the object, so whichever module made it also frees it.
// Inside one module use xgPointers.h (xg::UniquePtr, xg::SharedPtr, xg::RefPtr) instead.

namespace xg
{

    //
    // ------------------------------------------------------------
    // ABI-STABLE HANDLE TYPES
    // ------------------------------------------------------------
    //

    struct xgUniqueHandle
    {
        void* ptr;
        void (*destroy)(void*);
    };

    struct xgRefHandle
    {
        void* ptr;
        void (*add_ref)(void*);
        void (*release)(void*);
    };

    // lock returns a handle that already holds a reference (null ptr when expired); the caller owns it.
    struct xgWeakHandle
    {
        void* ptr;
        xgRefHandle(*lock)(void*);
    };


    //
    // ------------------------------------------------------------
    // UNIQUE OWNERSHIP WRAPPER
    // ------------------------------------------------------------
    //

    template<class T>
    class xgUnique
    {
    public:
        XG_FORCEINLINE xgUnique() : _handle{ nullptr, nullptr } {}
        XG_FORCEINLINE xgUnique(decltype(nullptr)) : _handle{ nullptr, nullptr } {}
        XG_FORCEINLINE explicit xgUnique(xgUniqueHandle handle) : _handle(handle) {}

        xgUnique(const xgUnique&) = delete;
        xgUnique& operator=(const xgUnique&) = delete;

        XG_FORCEINLINE xgUnique(xgUnique&& other) noexcept : _handle(other._handle)
        {
            other._handle = { nullptr, nullptr };
        }

        XG_FORCEINLINE xgUnique& operator=(xgUnique&& other) noexcept
        {
            if (this != &other)
            {
                reset();
                _handle = other._handle;
                other._handle = { nullptr, nullptr };
            }
            return *this;
        }

        XG_FORCEINLINE xgUnique& operator=(decltype(nullptr)) noexcept
        {
            reset();
            return *this;
        }

        XG_FORCEINLINE ~xgUnique()
        {
            reset();
        }

        XG_FORCEINLINE T* get() const { return static_cast<T*>(_handle.ptr); }
        XG_FORCEINLINE T* operator->() const { return get(); }
        XG_FORCEINLINE T& operator*() const { return *get(); }

        XG_FORCEINLINE void reset()
        {
            xgUniqueHandle old = _handle;
            _handle = { nullptr, nullptr };
            if (old.ptr && old.destroy)
                old.destroy(old.ptr);
        }

        XG_FORCEINLINE void reset(xgUniqueHandle handle)
        {
            xgUniqueHandle old = _handle;
            _handle = handle;
            if (old.ptr && old.destroy && old.ptr != handle.ptr)
                old.destroy(old.ptr);
        }

        // Gives up ownership without destroying; the caller must free the object through its module.
        XG_FORCEINLINE xgUniqueHandle release()
        {
            xgUniqueHandle old = _handle;
            _handle = { nullptr, nullptr };
            return old;
        }

        XG_FORCEINLINE void swap(xgUnique& other) noexcept
        {
            xgUniqueHandle tmp = _handle;
            _handle = other._handle;
            other._handle = tmp;
        }

        XG_FORCEINLINE bool valid() const { return _handle.ptr != nullptr; }
        XG_FORCEINLINE explicit operator bool() const { return valid(); }
        XG_FORCEINLINE bool operator==(decltype(nullptr)) const { return !valid(); }

    private:
        xgUniqueHandle _handle;
    };


    //
    // ------------------------------------------------------------
    // REFCOUNTED OWNERSHIP WRAPPER
    // ------------------------------------------------------------
    //

    template<class T>
    class xgRef
    {
    public:
        XG_FORCEINLINE xgRef() : _handle{ nullptr, nullptr, nullptr } {}
        XG_FORCEINLINE xgRef(decltype(nullptr)) : _handle{ nullptr, nullptr, nullptr } {}

        // Takes over the reference the handle already holds (no AddRef).
        XG_FORCEINLINE explicit xgRef(xgRefHandle handle) : _handle(handle) {}

        XG_FORCEINLINE static xgRef Adopt(xgRefHandle handle) { return xgRef(handle); }

        // Adds a reference of its own; the caller keeps theirs.
        XG_FORCEINLINE static xgRef Retain(xgRefHandle handle)
        {
            if (handle.ptr && handle.add_ref)
                handle.add_ref(handle.ptr);
            return xgRef(handle);
        }

        XG_FORCEINLINE xgRef(const xgRef& other) : _handle(other._handle)
        {
            if (_handle.ptr && _handle.add_ref)
                _handle.add_ref(_handle.ptr);
        }

        XG_FORCEINLINE xgRef& operator=(const xgRef& other)
        {
            if (other._handle.ptr && other._handle.add_ref)
                other._handle.add_ref(other._handle.ptr);
            xgRefHandle old = _handle;
            _handle = other._handle;
            if (old.ptr && old.release)
                old.release(old.ptr);
            return *this;
        }

        XG_FORCEINLINE xgRef(xgRef&& other) noexcept : _handle(other._handle)
        {
            other._handle = { nullptr, nullptr, nullptr };
        }

        XG_FORCEINLINE xgRef& operator=(xgRef&& other) noexcept
        {
            if (this != &other)
            {
                xgRefHandle old = _handle;
                _handle = other._handle;
                other._handle = { nullptr, nullptr, nullptr };
                if (old.ptr && old.release)
                    old.release(old.ptr);
            }
            return *this;
        }

        XG_FORCEINLINE ~xgRef()
        {
            reset();
        }

        XG_FORCEINLINE T* get() const { return static_cast<T*>(_handle.ptr); }
        XG_FORCEINLINE T* operator->() const { return get(); }
        XG_FORCEINLINE T& operator*() const { return *get(); }

        XG_FORCEINLINE void reset()
        {
            xgRefHandle old = _handle;
            _handle = { nullptr, nullptr, nullptr };
            if (old.ptr && old.release)
                old.release(old.ptr);
        }

        // Gives up the reference without releasing it.
        XG_FORCEINLINE xgRefHandle release()
        {
            xgRefHandle old = _handle;
            _handle = { nullptr, nullptr, nullptr };
            return old;
        }

        XG_FORCEINLINE const xgRefHandle& handle() const { return _handle; }

        XG_FORCEINLINE void swap(xgRef& other) noexcept
        {
            xgRefHandle tmp = _handle;
            _handle = other._handle;
            other._handle = tmp;
        }

        XG_FORCEINLINE bool valid() const { return _handle.ptr != nullptr; }
        XG_FORCEINLINE explicit operator bool() const { return valid(); }
        XG_FORCEINLINE bool operator==(decltype(nullptr)) const { return !valid(); }

    private:
        xgRefHandle _handle;
    };


    //
    // ------------------------------------------------------------
    // WEAK HANDLE WRAPPER
    // ------------------------------------------------------------
    //

    template<class T>
    class xgWeak
    {
    public:
        XG_FORCEINLINE xgWeak() : _handle{ nullptr, nullptr } {}
        XG_FORCEINLINE explicit xgWeak(xgWeakHandle handle) : _handle(handle) {}

        XG_FORCEINLINE xgWeak(const xgWeak& other) = default;
        XG_FORCEINLINE xgWeak& operator=(const xgWeak& other) = default;

        XG_FORCEINLINE xgWeak(xgWeak&& other) noexcept : _handle(other._handle)
        {
            other._handle = { nullptr, nullptr };
        }

        XG_FORCEINLINE xgWeak& operator=(xgWeak&& other) noexcept
        {
            if (this != &other)
            {
                _handle = other._handle;
                other._handle = { nullptr, nullptr };
            }
            return *this;
        }

        XG_FORCEINLINE xgRef<T> lock() const
        {
            if (!_handle.ptr || !_handle.lock)
                return xgRef<T>();

            return xgRef<T>::Adopt(_handle.lock(_handle.ptr));
        }

        XG_FORCEINLINE bool expired() const
        {
            return !lock().valid();
        }

        XG_FORCEINLINE void reset() { _handle = { nullptr, nullptr }; }

    private:
        xgWeakHandle _handle;
    };

}//namespace xg


//
// ------------------------------------------------------------
// EMPTY HANDLE HELPERS
// ------------------------------------------------------------
#define XG_EMPTY_UNIQUE_HANDLE() xg::xgUniqueHandle{ nullptr, nullptr }
#define XG_EMPTY_REF_HANDLE()    xg::xgRefHandle{ nullptr, nullptr, nullptr }
#define XG_EMPTY_WEAK_HANDLE()   xg::xgWeakHandle{ nullptr, nullptr }


//
// ------------------------------------------------------------
// TYPE-SAFE WRAPPER SHORTCUTS
// ------------------------------------------------------------
#define XG_DECLARE_UNIQUE(T) using T##Unique = ::xg::xgUnique<T>;
#define XG_DECLARE_REF(T)    using T##Ref    = ::xg::xgRef<T>;
#define XG_DECLARE_WEAK(T)   using T##Weak   = ::xg::xgWeak<T>;


//
// ------------------------------------------------------------
// UNIQUE HANDLE TYPE DECLARATION
// ------------------------------------------------------------
#define XG_DECLARE_UNIQUE_TYPE(T)                                      \
    extern "C" XG_MODULE_EXPORT void XG_##T##Destroy(void* p)          \
    { if (p) delete static_cast<T*>(p); }                              \
                                                                       \
    XG_FORCEINLINE xg::xgUniqueHandle Make##T##UniqueHandle(T* p)      \
    {                                                                  \
        return p ? xg::xgUniqueHandle{ p, &XG_##T##Destroy }           \
                 : XG_EMPTY_UNIQUE_HANDLE();                           \
    }                                                                  \
                                                                       \
    using T##Unique = xg::xgUnique<T>;


//
// ------------------------------------------------------------
// REFCOUNTED HANDLE TYPE DECLARATION
// ------------------------------------------------------------
// Make<T>RefHandle does not add a reference: wrap it with xgRef<T>::Adopt to take over the
// caller's reference, or xgRef<T>::Retain to add one.
#define XG_DECLARE_REFCOUNTED_TYPE(T)                                  \
    extern "C" XG_MODULE_EXPORT void XG_##T##AddRef(void* p)           \
    { if (p) static_cast<T*>(p)->AddRef(); }                           \
                                                                       \
    extern "C" XG_MODULE_EXPORT void XG_##T##Release(void* p)          \
    { if (p) static_cast<T*>(p)->Release(); }                          \
                                                                       \
    XG_FORCEINLINE xg::xgRefHandle Make##T##RefHandle(T* p)            \
    {                                                                  \
        return p ? xg::xgRefHandle{ p, &XG_##T##AddRef, &XG_##T##Release } \
                 : XG_EMPTY_REF_HANDLE();                              \
    }                                                                  \
                                                                       \
    using T##Ref = xg::xgRef<T>;
