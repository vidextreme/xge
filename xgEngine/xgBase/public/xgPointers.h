// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <atomic>
#include <cstddef>
#include <new>
#include <type_traits>
#include <utility>

// Owning pointers for use inside one module (they free with the module's own delete).
// Never pass them across a DLL boundary: use xgHandles.h (xgUnique, xgRef, xgWeak) there.

#if defined(_MSC_VER)
#define XG_NO_UNIQUE_ADDRESS [[msvc::no_unique_address]]
#else
#define XG_NO_UNIQUE_ADDRESS [[no_unique_address]]
#endif

namespace xg
{

    //
    // ------------------------------------------------------------
    // UNIQUE OWNERSHIP
    // ------------------------------------------------------------
    //

    template<class T>
    struct xgDefaultDelete
    {
        constexpr xgDefaultDelete() noexcept = default;

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgDefaultDelete(const xgDefaultDelete<U>&) noexcept {}

        void operator()(T* p) const
        {
            static_assert(sizeof(T) > 0, "xgDefaultDelete of an incomplete type");
            delete p;
        }
    };

    template<class T>
    struct xgDefaultDelete<T[]>
    {
        constexpr xgDefaultDelete() noexcept = default;

        void operator()(T* p) const
        {
            static_assert(sizeof(T) > 0, "xgDefaultDelete of an incomplete type");
            delete[] p;
        }
    };

    template<class T, class D = xgDefaultDelete<T>>
    class xgUniquePtr
    {
    public:
        using element_type = T;
        using pointer = T*;
        using deleter_type = D;

        constexpr xgUniquePtr() noexcept = default;
        constexpr xgUniquePtr(decltype(nullptr)) noexcept {}
        explicit xgUniquePtr(T* p) noexcept : _ptr(p) {}
        xgUniquePtr(T* p, const D& d) noexcept : _ptr(p), _deleter(d) {}

        xgUniquePtr(const xgUniquePtr&) = delete;
        xgUniquePtr& operator=(const xgUniquePtr&) = delete;

        xgUniquePtr(xgUniquePtr&& other) noexcept : _ptr(other._ptr), _deleter(std::move(other._deleter))
        {
            other._ptr = nullptr;
        }

        template<class U, class E, class = std::enable_if_t<std::is_convertible_v<U*, T*> && std::is_convertible_v<E, D>>>
        xgUniquePtr(xgUniquePtr<U, E>&& other) noexcept : _ptr(other.release()), _deleter(std::move(other.get_deleter())) {}

        xgUniquePtr& operator=(xgUniquePtr&& other) noexcept
        {
            if (this != &other)
            {
                reset(other.release());
                _deleter = std::move(other._deleter);
            }
            return *this;
        }

        template<class U, class E, class = std::enable_if_t<std::is_convertible_v<U*, T*> && std::is_assignable_v<D&, E&&>>>
        xgUniquePtr& operator=(xgUniquePtr<U, E>&& other) noexcept
        {
            reset(other.release());
            _deleter = std::move(other.get_deleter());
            return *this;
        }

        xgUniquePtr& operator=(decltype(nullptr)) noexcept
        {
            reset();
            return *this;
        }

        ~xgUniquePtr()
        {
            if (_ptr)
                _deleter(_ptr);
        }

        T* get() const noexcept { return _ptr; }
        T* operator->() const noexcept { return _ptr; }
        std::add_lvalue_reference_t<T> operator*() const { return *_ptr; }
        explicit operator bool() const noexcept { return _ptr != nullptr; }

        D& get_deleter() noexcept { return _deleter; }
        const D& get_deleter() const noexcept { return _deleter; }

        T* release() noexcept
        {
            T* p = _ptr;
            _ptr = nullptr;
            return p;
        }

        void reset(T* p = nullptr) noexcept
        {
            T* old = _ptr;
            _ptr = p;
            if (old)
                _deleter(old);
        }

        void swap(xgUniquePtr& other) noexcept
        {
            std::swap(_ptr, other._ptr);
            std::swap(_deleter, other._deleter);
        }

    private:
        T* _ptr = nullptr;
        XG_NO_UNIQUE_ADDRESS D _deleter;
    };

    template<class T, class D>
    class xgUniquePtr<T[], D>
    {
    public:
        using element_type = T;
        using pointer = T*;
        using deleter_type = D;

        constexpr xgUniquePtr() noexcept = default;
        constexpr xgUniquePtr(decltype(nullptr)) noexcept {}
        explicit xgUniquePtr(T* p) noexcept : _ptr(p) {}

        xgUniquePtr(const xgUniquePtr&) = delete;
        xgUniquePtr& operator=(const xgUniquePtr&) = delete;

        xgUniquePtr(xgUniquePtr&& other) noexcept : _ptr(other.release()), _deleter(std::move(other._deleter)) {}

        xgUniquePtr& operator=(xgUniquePtr&& other) noexcept
        {
            if (this != &other)
            {
                reset(other.release());
                _deleter = std::move(other._deleter);
            }
            return *this;
        }

        xgUniquePtr& operator=(decltype(nullptr)) noexcept
        {
            reset();
            return *this;
        }

        ~xgUniquePtr()
        {
            if (_ptr)
                _deleter(_ptr);
        }

        T* get() const noexcept { return _ptr; }
        T& operator[](std::size_t i) const { return _ptr[i]; }
        explicit operator bool() const noexcept { return _ptr != nullptr; }

        T* release() noexcept
        {
            T* p = _ptr;
            _ptr = nullptr;
            return p;
        }

        void reset(T* p = nullptr) noexcept
        {
            T* old = _ptr;
            _ptr = p;
            if (old)
                _deleter(old);
        }

        void swap(xgUniquePtr& other) noexcept
        {
            std::swap(_ptr, other._ptr);
            std::swap(_deleter, other._deleter);
        }

    private:
        T* _ptr = nullptr;
        XG_NO_UNIQUE_ADDRESS D _deleter;
    };

    template<class T, class D, class U, class E>
    bool operator==(const xgUniquePtr<T, D>& a, const xgUniquePtr<U, E>& b) noexcept { return a.get() == b.get(); }

    template<class T, class D>
    bool operator==(const xgUniquePtr<T, D>& a, decltype(nullptr)) noexcept { return !a; }

    template<class T, class... Args, std::enable_if_t<!std::is_array_v<T>, int> = 0>
    xgUniquePtr<T> xgMakeUnique(Args&&... args)
    {
        return xgUniquePtr<T>(new T(std::forward<Args>(args)...));
    }

    template<class T, std::enable_if_t<std::is_unbounded_array_v<T>, int> = 0>
    xgUniquePtr<T> xgMakeUnique(std::size_t count)
    {
        return xgUniquePtr<T>(new std::remove_extent_t<T>[count]());
    }


    //
    // ------------------------------------------------------------
    // SHARED / WEAK OWNERSHIP (non-intrusive, thread-safe counts)
    // ------------------------------------------------------------
    //

    namespace detail
    {
        struct xgAdoptBlock {};

        // _weak holds one extra count while any strong reference exists.
        class xgSharedBlock
        {
        public:
            xgSharedBlock() noexcept = default;
            xgSharedBlock(const xgSharedBlock&) = delete;
            xgSharedBlock& operator=(const xgSharedBlock&) = delete;

            void AddStrong() noexcept { _strong.fetch_add(1, std::memory_order_relaxed); }

            bool TryAddStrong() noexcept
            {
                long count = _strong.load(std::memory_order_relaxed);
                while (count != 0)
                {
                    if (_strong.compare_exchange_weak(count, count + 1, std::memory_order_acq_rel, std::memory_order_relaxed))
                        return true;
                }
                return false;
            }

            void ReleaseStrong() noexcept
            {
                if (_strong.fetch_sub(1, std::memory_order_acq_rel) == 1)
                {
                    DestroyObject();
                    ReleaseWeak();
                }
            }

            void AddWeak() noexcept { _weak.fetch_add(1, std::memory_order_relaxed); }

            void ReleaseWeak() noexcept
            {
                if (_weak.fetch_sub(1, std::memory_order_acq_rel) == 1)
                    DestroyBlock();
            }

            long StrongCount() const noexcept { return _strong.load(std::memory_order_relaxed); }

        protected:
            virtual ~xgSharedBlock() = default;
            virtual void DestroyObject() noexcept = 0;
            virtual void DestroyBlock() noexcept = 0;

        private:
            std::atomic<long> _strong{ 1 };
            std::atomic<long> _weak{ 1 };
        };

        template<class T, class D>
        class xgSharedBlockPointer final : public xgSharedBlock
        {
        public:
            xgSharedBlockPointer(T* p, D d) noexcept : _ptr(p), _deleter(std::move(d)) {}

        protected:
            void DestroyObject() noexcept override { _deleter(_ptr); }
            void DestroyBlock() noexcept override { delete this; }

        private:
            T* _ptr;
            XG_NO_UNIQUE_ADDRESS D _deleter;
        };

        template<class T>
        class xgSharedBlockInline final : public xgSharedBlock
        {
        public:
            template<class... Args>
            explicit xgSharedBlockInline(Args&&... args)
            {
                ::new (static_cast<void*>(&_storage)) T(std::forward<Args>(args)...);
            }

            T* Get() noexcept { return std::launder(reinterpret_cast<T*>(&_storage)); }

        protected:
            void DestroyObject() noexcept override { Get()->~T(); }
            void DestroyBlock() noexcept override { delete this; }

        private:
            alignas(T) unsigned char _storage[sizeof(T)];
        };
    }

    template<class T> class xgWeakPtr;

    template<class T>
    class xgSharedPtr
    {
    public:
        using element_type = T;

        constexpr xgSharedPtr() noexcept = default;
        constexpr xgSharedPtr(decltype(nullptr)) noexcept {}

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        explicit xgSharedPtr(U* p)
        {
            if (p)
            {
                _ptr = p;
                _block = new detail::xgSharedBlockPointer<U, xgDefaultDelete<U>>(p, xgDefaultDelete<U>());
            }
        }

        template<class U, class D, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgSharedPtr(U* p, D d)
        {
            if (p)
            {
                _ptr = p;
                _block = new detail::xgSharedBlockPointer<U, D>(p, std::move(d));
            }
        }

        template<class U, class D, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgSharedPtr(xgUniquePtr<U, D>&& other)
        {
            if (other)
            {
                D d = std::move(other.get_deleter());
                U* p = other.release();
                _ptr = p;
                _block = new detail::xgSharedBlockPointer<U, D>(p, std::move(d));
            }
        }

        xgSharedPtr(const xgSharedPtr& other) noexcept : _ptr(other._ptr), _block(other._block)
        {
            if (_block)
                _block->AddStrong();
        }

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgSharedPtr(const xgSharedPtr<U>& other) noexcept : _ptr(other._ptr), _block(other._block)
        {
            if (_block)
                _block->AddStrong();
        }

        xgSharedPtr(xgSharedPtr&& other) noexcept : _ptr(other._ptr), _block(other._block)
        {
            other._ptr = nullptr;
            other._block = nullptr;
        }

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgSharedPtr(xgSharedPtr<U>&& other) noexcept : _ptr(other._ptr), _block(other._block)
        {
            other._ptr = nullptr;
            other._block = nullptr;
        }

        // Shares other's ownership but points at p (a member or a cast of it).
        template<class U>
        xgSharedPtr(const xgSharedPtr<U>& other, T* p) noexcept : _ptr(p), _block(other._block)
        {
            if (_block)
                _block->AddStrong();
        }

        xgSharedPtr& operator=(const xgSharedPtr& other) noexcept
        {
            xgSharedPtr(other).swap(*this);
            return *this;
        }

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgSharedPtr& operator=(const xgSharedPtr<U>& other) noexcept
        {
            xgSharedPtr(other).swap(*this);
            return *this;
        }

        xgSharedPtr& operator=(xgSharedPtr&& other) noexcept
        {
            xgSharedPtr(std::move(other)).swap(*this);
            return *this;
        }

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgSharedPtr& operator=(xgSharedPtr<U>&& other) noexcept
        {
            xgSharedPtr(std::move(other)).swap(*this);
            return *this;
        }

        template<class U, class D, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgSharedPtr& operator=(xgUniquePtr<U, D>&& other)
        {
            xgSharedPtr(std::move(other)).swap(*this);
            return *this;
        }

        xgSharedPtr& operator=(decltype(nullptr)) noexcept
        {
            reset();
            return *this;
        }

        ~xgSharedPtr()
        {
            if (_block)
                _block->ReleaseStrong();
        }

        T* get() const noexcept { return _ptr; }
        T* operator->() const noexcept { return _ptr; }
        std::add_lvalue_reference_t<T> operator*() const noexcept { return *_ptr; }
        explicit operator bool() const noexcept { return _ptr != nullptr; }

        long use_count() const noexcept { return _block ? _block->StrongCount() : 0; }

        void reset() noexcept { xgSharedPtr().swap(*this); }

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        void reset(U* p) { xgSharedPtr(p).swap(*this); }

        void swap(xgSharedPtr& other) noexcept
        {
            std::swap(_ptr, other._ptr);
            std::swap(_block, other._block);
        }

    private:
        template<class U> friend class xgSharedPtr;
        template<class U> friend class xgWeakPtr;
        template<class U, class... Args> friend xgSharedPtr<U> xgMakeShared(Args&&... args);

        xgSharedPtr(detail::xgAdoptBlock, T* p, detail::xgSharedBlock* block) noexcept : _ptr(p), _block(block) {}

        T* _ptr = nullptr;
        detail::xgSharedBlock* _block = nullptr;
    };

    template<class T, class U>
    bool operator==(const xgSharedPtr<T>& a, const xgSharedPtr<U>& b) noexcept { return a.get() == b.get(); }

    template<class T>
    bool operator==(const xgSharedPtr<T>& a, decltype(nullptr)) noexcept { return !a; }

    template<class T, class... Args>
    xgSharedPtr<T> xgMakeShared(Args&&... args)
    {
        auto* block = new detail::xgSharedBlockInline<T>(std::forward<Args>(args)...);
        return xgSharedPtr<T>(detail::xgAdoptBlock{}, block->Get(), block);
    }

    template<class T, class U>
    xgSharedPtr<T> xgStaticPointerCast(const xgSharedPtr<U>& p) noexcept
    {
        return xgSharedPtr<T>(p, static_cast<T*>(p.get()));
    }

    template<class T, class U>
    xgSharedPtr<T> xgDynamicPointerCast(const xgSharedPtr<U>& p) noexcept
    {
        T* cast = dynamic_cast<T*>(p.get());
        return cast ? xgSharedPtr<T>(p, cast) : xgSharedPtr<T>();
    }

    template<class T>
    class xgWeakPtr
    {
    public:
        constexpr xgWeakPtr() noexcept = default;

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgWeakPtr(const xgSharedPtr<U>& shared) noexcept : _ptr(shared._ptr), _block(shared._block)
        {
            if (_block)
                _block->AddWeak();
        }

        xgWeakPtr(const xgWeakPtr& other) noexcept : _ptr(other._ptr), _block(other._block)
        {
            if (_block)
                _block->AddWeak();
        }

        xgWeakPtr(xgWeakPtr&& other) noexcept : _ptr(other._ptr), _block(other._block)
        {
            other._ptr = nullptr;
            other._block = nullptr;
        }

        xgWeakPtr& operator=(const xgWeakPtr& other) noexcept
        {
            xgWeakPtr(other).swap(*this);
            return *this;
        }

        xgWeakPtr& operator=(xgWeakPtr&& other) noexcept
        {
            xgWeakPtr(std::move(other)).swap(*this);
            return *this;
        }

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgWeakPtr& operator=(const xgSharedPtr<U>& shared) noexcept
        {
            xgWeakPtr(shared).swap(*this);
            return *this;
        }

        ~xgWeakPtr()
        {
            if (_block)
                _block->ReleaseWeak();
        }

        xgSharedPtr<T> lock() const noexcept
        {
            if (_block && _block->TryAddStrong())
                return xgSharedPtr<T>(detail::xgAdoptBlock{}, _ptr, _block);
            return xgSharedPtr<T>();
        }

        bool expired() const noexcept { return !_block || _block->StrongCount() == 0; }
        long use_count() const noexcept { return _block ? _block->StrongCount() : 0; }

        void reset() noexcept { xgWeakPtr().swap(*this); }

        void swap(xgWeakPtr& other) noexcept
        {
            std::swap(_ptr, other._ptr);
            std::swap(_block, other._block);
        }

    private:
        T* _ptr = nullptr;
        detail::xgSharedBlock* _block = nullptr;
    };


    //
    // ------------------------------------------------------------
    // INTRUSIVE REFCOUNT (T has AddRef / Release)
    // ------------------------------------------------------------
    //

    template<class T>
    class xgRefPtr
    {
    public:
        using element_type = T;

        constexpr xgRefPtr() noexcept = default;
        constexpr xgRefPtr(decltype(nullptr)) noexcept {}

        // Takes over the reference the caller holds (no AddRef).
        static xgRefPtr Adopt(T* p) noexcept
        {
            xgRefPtr r;
            r._ptr = p;
            return r;
        }

        // Adds a reference of its own.
        static xgRefPtr Retain(T* p) noexcept
        {
            if (p)
                p->AddRef();
            return Adopt(p);
        }

        xgRefPtr(const xgRefPtr& other) noexcept : _ptr(other._ptr)
        {
            if (_ptr)
                _ptr->AddRef();
        }

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgRefPtr(const xgRefPtr<U>& other) noexcept : _ptr(other.get())
        {
            if (_ptr)
                _ptr->AddRef();
        }

        xgRefPtr(xgRefPtr&& other) noexcept : _ptr(other._ptr) { other._ptr = nullptr; }

        template<class U, class = std::enable_if_t<std::is_convertible_v<U*, T*>>>
        xgRefPtr(xgRefPtr<U>&& other) noexcept : _ptr(other.release()) {}

        xgRefPtr& operator=(const xgRefPtr& other) noexcept
        {
            xgRefPtr(other).swap(*this);
            return *this;
        }

        xgRefPtr& operator=(xgRefPtr&& other) noexcept
        {
            xgRefPtr(std::move(other)).swap(*this);
            return *this;
        }

        xgRefPtr& operator=(decltype(nullptr)) noexcept
        {
            reset();
            return *this;
        }

        ~xgRefPtr()
        {
            if (_ptr)
                _ptr->Release();
        }

        T* get() const noexcept { return _ptr; }
        T* operator->() const noexcept { return _ptr; }
        T& operator*() const noexcept { return *_ptr; }
        explicit operator bool() const noexcept { return _ptr != nullptr; }

        // Gives up the reference without releasing it.
        T* release() noexcept
        {
            T* p = _ptr;
            _ptr = nullptr;
            return p;
        }

        void reset() noexcept { xgRefPtr().swap(*this); }

        void swap(xgRefPtr& other) noexcept { std::swap(_ptr, other._ptr); }

    private:
        T* _ptr = nullptr;
    };

    template<class T, class U>
    bool operator==(const xgRefPtr<T>& a, const xgRefPtr<U>& b) noexcept { return a.get() == b.get(); }

    template<class T>
    bool operator==(const xgRefPtr<T>& a, decltype(nullptr)) noexcept { return !a; }

}//namespace xg
