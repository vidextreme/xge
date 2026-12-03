// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "RendererDX12.h"
#include "xgWindow.h"
#include "xgLog.h"
#include "dxil.ui.textured.h"
#include <chrono>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace xg {

    namespace
    {
        D3D12_RESOURCE_BARRIER Transition(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
        {
            D3D12_RESOURCE_BARRIER barrier = {};
            barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
            barrier.Transition.pResource = resource;
            barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
            barrier.Transition.StateBefore = before;
            barrier.Transition.StateAfter = after;
            return barrier;
        }

        bool CreateBufferResource(ID3D12Device* device, D3D12_HEAP_TYPE type, size_t size, D3D12_RESOURCE_STATES state,
            Microsoft::WRL::ComPtr<ID3D12Resource>& buffer)
        {
            D3D12_HEAP_PROPERTIES heap = {};
            heap.Type = type;

            D3D12_RESOURCE_DESC desc = {};
            desc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
            desc.Width = size;
            desc.Height = 1;
            desc.DepthOrArraySize = 1;
            desc.MipLevels = 1;
            desc.SampleDesc.Count = 1;
            desc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;

            buffer.Reset();
            return SUCCEEDED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
                state, nullptr, IID_PPV_ARGS(&buffer)));
        }

        bool CreateUploadBuffer(ID3D12Device* device, size_t size, Microsoft::WRL::ComPtr<ID3D12Resource>& buffer)
        {
            return CreateBufferResource(device, D3D12_HEAP_TYPE_UPLOAD, size, D3D12_RESOURCE_STATE_GENERIC_READ, buffer);
        }

        UINT64 AlignUp(UINT64 value, UINT64 alignment)
        {
            return (value + alignment - 1) & ~(alignment - 1);
        }

        double MillisecondsSince(std::chrono::steady_clock::time_point start)
        {
            return std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        }
    }

    GpuEvent::GpuEvent(ID3D12GraphicsCommandList* list, const char* format, ...) : _list(list)
    {
        char text[128];
        va_list args;
        va_start(args, format);
        std::vsnprintf(text, sizeof(text), format, args);
        va_end(args);
        wchar_t wide[128];
        size_t length = 0;
        for (; text[length] && length + 1 < 128; ++length)
            wide[length] = static_cast<wchar_t>(static_cast<unsigned char>(text[length]));
        wide[length] = 0;
        _list->BeginEvent(0, wide, static_cast<UINT>((length + 1) * sizeof(wchar_t)));
    }

    GpuEvent::~GpuEvent()
    {
        _list->EndEvent();
    }

    RendererDX12::~RendererDX12()
    {
        if (_commandQueue && _fence && _fenceEvent)
            WaitForGPU();

        _surfaces.clear();
        _renderViews.clear();
        _textures.clear();
        _retired.clear();
        ReleaseRenderTargets(_main);

        if (_fenceEvent)
        {
            CloseHandle(_fenceEvent);
            _fenceEvent = nullptr;
        }
    }

    void __stdcall RendererDX12::OnDebugMessage(D3D12_MESSAGE_CATEGORY, D3D12_MESSAGE_SEVERITY severity, D3D12_MESSAGE_ID id,
        LPCSTR description, void*)
    {
        if (severity > D3D12_MESSAGE_SEVERITY_WARNING || id == D3D12_MESSAGE_ID_CLEARRENDERTARGETVIEW_MISMATCHINGCLEARVALUE
            || id == D3D12_MESSAGE_ID_CLEARDEPTHSTENCILVIEW_MISMATCHINGCLEARVALUE)
            return;
        xg::Log(severity == D3D12_MESSAGE_SEVERITY_WARNING ? xg::MessageType::Warning : xg::MessageType::Error,
            "[D3D12] %s (id %d)", description ? description : "", static_cast<int>(id));
    }

    bool RendererDX12::Check(HRESULT hr, const char* what)
    {
        if (SUCCEEDED(hr))
            return true;
        xg::Log(xg::MessageType::Error, "RendererDX12: %s failed (hr=0x%08X)", what, static_cast<unsigned>(hr));
        return false;
    }

    bool RendererDX12::Initialize(Window& window)
    {
        _main.Hwnd = static_cast<HWND>(window.GetNativeHandle());
        if (!_main.Hwnd)
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: window has no native handle");
            return false;
        }

        char stats[8] = {};
        _statsEnabled = GetEnvironmentVariableA("XG_RENDER_STATS", stats, sizeof(stats)) > 0 && stats[0] != '0';

        if (!CreateDevice() || !CreateSwapChain(_main) || !CreateCommandObjects()
            || !CreateFenceObjects())
            return false;
        BeginFrame();
        if (!CreateUIPipeline())
            return false;
        if (!CreateScenePipeline())
            xg::Log(xg::MessageType::Warning, "RendererDX12: scene pipeline unavailable, render views disabled");

        xg::Log(xg::MessageType::Success, "RendererDX12: initialized (%ux%u)", _main.Width, _main.Height);
        return true;
    }

    bool RendererDX12::CreateDevice()
    {
        UINT dxgiFlags = 0;
#ifdef _DEBUG
        ComPtr<ID3D12Debug> debug;
        if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debug))))
        {
            debug->EnableDebugLayer();
            dxgiFlags |= DXGI_CREATE_FACTORY_DEBUG;
        }
#endif
        if (!Check(CreateDXGIFactory2(dxgiFlags, IID_PPV_ARGS(&_factory)), "CreateDXGIFactory2"))
            return false;

        ComPtr<IDXGIAdapter1> adapter;
        for (UINT i = 0; _factory->EnumAdapters1(i, &adapter) != DXGI_ERROR_NOT_FOUND; ++i)
        {
            DXGI_ADAPTER_DESC1 desc = {};
            adapter->GetDesc1(&desc);
            if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) == 0
                && SUCCEEDED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&_device))))
                break;
            adapter.Reset();
        }
        if (!_device && !Check(D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&_device)), "D3D12CreateDevice"))
            return false;

        D3D12_COMMAND_QUEUE_DESC queueDesc = {};
        queueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        if (!Check(_device->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&_commandQueue)), "CreateCommandQueue"))
            return false;
        _commandQueue->SetName(L"Direct Queue");

        _rtvDescriptorSize = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
#ifdef _DEBUG
        ComPtr<ID3D12InfoQueue1> infoQueue;
        if (SUCCEEDED(_device.As(&infoQueue)))
        {
            DWORD cookie = 0;
            infoQueue->RegisterMessageCallback(&RendererDX12::OnDebugMessage, D3D12_MESSAGE_CALLBACK_FLAG_NONE, nullptr, &cookie);
        }
#endif
        return true;
    }

    bool RendererDX12::CreateSwapChain(Surface& surface)
    {
        RECT rect = {};
        GetClientRect(surface.Hwnd, &rect);
        surface.Width = static_cast<UINT>((std::max)(1L, rect.right - rect.left));
        surface.Height = static_cast<UINT>((std::max)(1L, rect.bottom - rect.top));

        DXGI_SWAP_CHAIN_DESC1 swapDesc = {};
        swapDesc.BufferCount = FrameCount;
        swapDesc.Width = surface.Width;
        swapDesc.Height = surface.Height;
        swapDesc.Format = BackBufferFormat;
        swapDesc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        swapDesc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        swapDesc.SampleDesc.Count = 1;

        ComPtr<IDXGISwapChain1> swapChain1;
        if (!Check(_factory->CreateSwapChainForHwnd(_commandQueue.Get(), surface.Hwnd, &swapDesc, nullptr, nullptr, &swapChain1), "CreateSwapChainForHwnd"))
            return false;
        _factory->MakeWindowAssociation(surface.Hwnd, DXGI_MWA_NO_ALT_ENTER);

        if (!Check(swapChain1.As(&surface.SwapChain), "IDXGISwapChain3 query"))
            return false;
        surface.FrameIndex = surface.SwapChain->GetCurrentBackBufferIndex();
        return CreateRenderTargets(surface);
    }

    bool RendererDX12::CreateRenderTargets(Surface& surface)
    {
        if (!surface.RtvHeap)
        {
            D3D12_DESCRIPTOR_HEAP_DESC heapDesc = {};
            heapDesc.NumDescriptors = FrameCount;
            heapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
            if (!Check(_device->CreateDescriptorHeap(&heapDesc, IID_PPV_ARGS(&surface.RtvHeap)), "CreateDescriptorHeap (RTV)"))
                return false;
        }

        D3D12_CPU_DESCRIPTOR_HANDLE rtvHandle = surface.RtvHeap->GetCPUDescriptorHandleForHeapStart();
        for (UINT i = 0; i < FrameCount; ++i)
        {
            if (!Check(surface.SwapChain->GetBuffer(i, IID_PPV_ARGS(&surface.RenderTargets[i])), "GetBuffer"))
                return false;
            surface.RenderTargets[i]->SetName(surface.Id == 0 ? L"Main Back Buffer" : L"Viewport Back Buffer");
            _device->CreateRenderTargetView(surface.RenderTargets[i].Get(), nullptr, rtvHandle);
            rtvHandle.ptr += _rtvDescriptorSize;
        }
        return true;
    }

    void RendererDX12::ReleaseRenderTargets(Surface& surface)
    {
        for (UINT i = 0; i < FrameCount; ++i)
            surface.RenderTargets[i].Reset();
    }

    bool RendererDX12::CreateCommandObjects()
    {
        for (UINT i = 0; i < FrameCount; ++i)
        {
            FrameContext& frame = _frames[i];
            if (!Check(_device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&frame.Allocator)), "CreateCommandAllocator")
                || !Check(_device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&frame.UploadAllocator)), "CreateCommandAllocator (upload)"))
                return false;
            frame.Allocator->SetName(i == 0 ? L"Frame 0 Allocator" : L"Frame 1 Allocator");
            frame.UploadAllocator->SetName(i == 0 ? L"Frame 0 Upload Allocator" : L"Frame 1 Upload Allocator");
        }

        if (!Check(_device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, _frames[0].Allocator.Get(), nullptr, IID_PPV_ARGS(&_commandList)), "CreateCommandList")
            || !Check(_commandList->Close(), "CommandList Close"))
            return false;
        if (!Check(_device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, _frames[0].UploadAllocator.Get(), nullptr, IID_PPV_ARGS(&_uploadList)), "CreateCommandList (upload)")
            || !Check(_uploadList->Close(), "CommandList Close (upload)"))
            return false;
        _commandList->SetName(L"Frame Commands");
        _uploadList->SetName(L"Upload Commands");
        return true;
    }

    bool RendererDX12::CreateFenceObjects()
    {
        if (!Check(_device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&_fence)), "CreateFence"))
            return false;
        _fence->SetName(L"Frame Fence");
        _nextFence = 1;
        _fenceEvent = CreateEvent(nullptr, FALSE, FALSE, nullptr);
        if (!_fenceEvent)
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: CreateEvent failed");
            return false;
        }
        return true;
    }

    bool RendererDX12::CreateUIPipeline()
    {
        D3D12_DESCRIPTOR_RANGE range = {};
        range.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
        range.NumDescriptors = 1;
        range.BaseShaderRegister = 0;
        range.OffsetInDescriptorsFromTableStart = 0;

        D3D12_ROOT_PARAMETER params[2] = {};
        params[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        params[0].Constants.ShaderRegister = 0;
        params[0].Constants.Num32BitValues = 16;
        params[0].ShaderVisibility = D3D12_SHADER_VISIBILITY_VERTEX;
        params[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        params[1].DescriptorTable.NumDescriptorRanges = 1;
        params[1].DescriptorTable.pDescriptorRanges = &range;
        params[1].ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;

        D3D12_STATIC_SAMPLER_DESC sampler = {};
        sampler.Filter = D3D12_FILTER_MIN_MAG_MIP_LINEAR;
        sampler.AddressU = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
        sampler.AddressV = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
        sampler.AddressW = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
        sampler.ComparisonFunc = D3D12_COMPARISON_FUNC_ALWAYS;
        sampler.BorderColor = D3D12_STATIC_BORDER_COLOR_TRANSPARENT_BLACK;
        sampler.MaxLOD = D3D12_FLOAT32_MAX;
        sampler.ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;

        D3D12_ROOT_SIGNATURE_DESC rootDesc = {};
        rootDesc.NumParameters = 2;
        rootDesc.pParameters = params;
        rootDesc.NumStaticSamplers = 1;
        rootDesc.pStaticSamplers = &sampler;
        rootDesc.Flags = D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT
            | D3D12_ROOT_SIGNATURE_FLAG_DENY_HULL_SHADER_ROOT_ACCESS
            | D3D12_ROOT_SIGNATURE_FLAG_DENY_DOMAIN_SHADER_ROOT_ACCESS
            | D3D12_ROOT_SIGNATURE_FLAG_DENY_GEOMETRY_SHADER_ROOT_ACCESS;

        ComPtr<ID3DBlob> signature;
        ComPtr<ID3DBlob> error;
        if (FAILED(D3D12SerializeRootSignature(&rootDesc, D3D_ROOT_SIGNATURE_VERSION_1, &signature, &error)))
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: root signature: %s",
                error ? static_cast<const char*>(error->GetBufferPointer()) : "unknown error");
            return false;
        }
        if (!Check(_device->CreateRootSignature(0, signature->GetBufferPointer(), signature->GetBufferSize(), IID_PPV_ARGS(&_uiRootSignature)), "CreateRootSignature"))
            return false;

        static_assert(sizeof(UIVertex) == 20, "UIVertex layout must match the UI input layout");
        D3D12_INPUT_ELEMENT_DESC layout[] = {
            { "POSITION", 0, DXGI_FORMAT_R32G32_FLOAT,   0, offsetof(UIVertex, Position),     D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
            { "TEXCOORD", 0, DXGI_FORMAT_R32G32_FLOAT,   0, offsetof(UIVertex, UV),     D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
            { "COLOR",    0, DXGI_FORMAT_R8G8B8A8_UNORM, 0, offsetof(UIVertex, Color), D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
        };

        D3D12_GRAPHICS_PIPELINE_STATE_DESC pso = {};
        pso.pRootSignature = _uiRootSignature.Get();
        pso.VS = { shaders::dxil::_uiTexturedVS, sizeof(shaders::dxil::_uiTexturedVS) };
        pso.PS = { shaders::dxil::_uiTexturedPS, sizeof(shaders::dxil::_uiTexturedPS) };
        pso.InputLayout = { layout, 3 };
        pso.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
        pso.NumRenderTargets = 1;
        pso.RTVFormats[0] = BackBufferFormat;
        pso.SampleMask = UINT_MAX;
        pso.SampleDesc.Count = 1;

        D3D12_RENDER_TARGET_BLEND_DESC& blend = pso.BlendState.RenderTarget[0];
        blend.BlendEnable = TRUE;
        blend.SrcBlend = D3D12_BLEND_SRC_ALPHA;
        blend.DestBlend = D3D12_BLEND_INV_SRC_ALPHA;
        blend.BlendOp = D3D12_BLEND_OP_ADD;
        blend.SrcBlendAlpha = D3D12_BLEND_ONE;
        blend.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
        blend.BlendOpAlpha = D3D12_BLEND_OP_ADD;
        blend.RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;

        pso.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
        pso.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
        pso.RasterizerState.DepthClipEnable = TRUE;
        pso.DepthStencilState.DepthEnable = FALSE;
        pso.DepthStencilState.StencilEnable = FALSE;

        if (!Check(_device->CreateGraphicsPipelineState(&pso, IID_PPV_ARGS(&_uiPipeline)), "CreateGraphicsPipelineState (UI)"))
            return false;

        D3D12_DESCRIPTOR_HEAP_DESC srvDesc = {};
        srvDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
        srvDesc.NumDescriptors = SrvHeapSize;
        srvDesc.Flags = D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE;
        if (!Check(_device->CreateDescriptorHeap(&srvDesc, IID_PPV_ARGS(&_srvHeap)), "CreateDescriptorHeap (SRV)"))
            return false;
        _srvHeap->SetName(L"Texture SRV Heap");
        _srvDescriptorSize = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);

        _textures.resize(MaxTextures);
        _freeTextureSlots.reserve(MaxTextures);
        for (UINT i = MaxTextures; i > 0; --i)
            _freeTextureSlots.push_back(i - 1);
        _freeSrvs.reserve(SrvHeapSize);
        for (UINT i = SrvHeapSize; i > 0; --i)
            _freeSrvs.push_back(i - 1);
        return true;
    }

    UINT64 RendererDX12::Signal()
    {
        FlushUploads();
        const UINT64 value = _nextFence;
        if (FAILED(_commandQueue->Signal(_fence.Get(), value)))
            return 0;
        ++_nextFence;
        return value;
    }

    bool RendererDX12::WaitForFence(UINT64 value)
    {
        if (value == 0 || _fence->GetCompletedValue() >= value)
            return true;
        if (FAILED(_fence->SetEventOnCompletion(value, _fenceEvent)))
            return false;
        WaitForSingleObject(_fenceEvent, INFINITE);
        return true;
    }

    bool RendererDX12::WaitForGPU()
    {
        const UINT64 value = Signal();
        if (value == 0 || !WaitForFence(value))
            return false;
        ReleaseRetired();
        return true;
    }

    void RendererDX12::BeginFrame()
    {
        FrameContext& frame = _frames[_frame];
        const auto start = std::chrono::steady_clock::now();
        WaitForFence(frame.FenceValue);
        _lastWaitMs = MillisecondsSince(start);
        frame.Allocator->Reset();
        frame.UploadAllocator->Reset();
        frame.Arena.Offset = 0;
        ++_frameSerial;
        ReleaseRetired();
    }

    void RendererDX12::EndFrame()
    {
        _frames[_frame].FenceValue = Signal();
        _frame = (_frame + 1) % FrameCount;
        BeginFrame();
    }

    void RendererDX12::ReleaseRetired()
    {
        const UINT64 completed = _fence->GetCompletedValue();
        size_t kept = 0;
        for (size_t i = 0; i < _retired.size(); ++i)
        {
            if (_retired[i].Fence > completed)
                _retired[kept++] = std::move(_retired[i]);
        }
        _retired.resize(kept);

        kept = 0;
        for (size_t i = 0; i < _retiredSrvs.size(); ++i)
        {
            if (_retiredSrvs[i].Fence > completed)
                _retiredSrvs[kept++] = _retiredSrvs[i];
            else
                _freeSrvs.push_back(_retiredSrvs[i].Index);
        }
        _retiredSrvs.resize(kept);
    }

    void RendererDX12::Retire(ComPtr<ID3D12Pageable> object)
    {
        if (object)
            _retired.push_back({ _nextFence, std::move(object) });
    }

    UINT RendererDX12::AllocateSrv()
    {
        if (_freeSrvs.empty())
            ReleaseRetired();
        if (_freeSrvs.empty())
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: out of texture descriptors");
            return UINT_MAX;
        }
        const UINT index = _freeSrvs.back();
        _freeSrvs.pop_back();
        return index;
    }

    void RendererDX12::RetireSrv(UINT index)
    {
        if (index != UINT_MAX)
            _retiredSrvs.push_back({ _nextFence, index });
    }

    D3D12_CPU_DESCRIPTOR_HANDLE RendererDX12::SrvCpu(UINT index) const
    {
        D3D12_CPU_DESCRIPTOR_HANDLE cpu = _srvHeap->GetCPUDescriptorHandleForHeapStart();
        cpu.ptr += static_cast<SIZE_T>(index) * _srvDescriptorSize;
        return cpu;
    }

    D3D12_GPU_DESCRIPTOR_HANDLE RendererDX12::TextureSrv(uint64_t id)
    {
        const UITexture* texture = FindTexture(id);
        if (!texture)
            texture = FindTexture(_whiteTexture);
        D3D12_GPU_DESCRIPTOR_HANDLE gpu = _srvHeap->GetGPUDescriptorHandleForHeapStart();
        if (texture)
            gpu.ptr += static_cast<UINT64>(texture->Srv) * _srvDescriptorSize;
        return gpu;
    }

    bool RendererDX12::AllocateFrame(UINT64 size, UINT64 alignment, ArenaSlice& slice)
    {
        FrameArena& arena = _frames[_frame].Arena;
        UINT64 offset = AlignUp(arena.Offset, alignment);
        if (!arena.Buffer || offset + size > arena.Size)
        {
            const UINT64 grown = (std::max)((std::max)(arena.Size * 2, AlignUp(size, 65536)), static_cast<UINT64>(1) << 20);
            ComPtr<ID3D12Resource> buffer;
            void* mapped = nullptr;
            D3D12_RANGE noRead = { 0, 0 };
            if (!CreateUploadBuffer(_device.Get(), static_cast<size_t>(grown), buffer) || FAILED(buffer->Map(0, &noRead, &mapped)))
            {
                xg::Log(xg::MessageType::Error, "RendererDX12: frame upload arena of %llu bytes failed", static_cast<unsigned long long>(grown));
                return false;
            }
            buffer->SetName(L"Frame Upload Arena");
            Retire(arena.Buffer);
            arena.Buffer = buffer;
            arena.Mapped = static_cast<uint8_t*>(mapped);
            arena.Gpu = buffer->GetGPUVirtualAddress();
            arena.Size = grown;
            offset = 0;
        }
        slice.Cpu = arena.Mapped + offset;
        slice.Gpu = arena.Gpu + offset;
        slice.Resource = arena.Buffer.Get();
        slice.Offset = offset;
        arena.Offset = offset + size;
        return true;
    }

    bool RendererDX12::AllocateStaging(UINT64 size, UINT64 alignment, ArenaSlice& slice)
    {
        if (size <= StagingArenaLimit)
            return AllocateFrame(size, alignment, slice);
        ComPtr<ID3D12Resource> buffer;
        void* mapped = nullptr;
        D3D12_RANGE noRead = { 0, 0 };
        if (!CreateUploadBuffer(_device.Get(), static_cast<size_t>(size), buffer) || FAILED(buffer->Map(0, &noRead, &mapped)))
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: staging buffer of %llu bytes failed", static_cast<unsigned long long>(size));
            return false;
        }
        buffer->SetName(L"Staging Buffer");
        slice.Cpu = static_cast<uint8_t*>(mapped);
        slice.Gpu = buffer->GetGPUVirtualAddress();
        slice.Resource = buffer.Get();
        slice.Offset = 0;
        Retire(buffer);
        return true;
    }

    ID3D12GraphicsCommandList* RendererDX12::UploadList()
    {
        if (!_uploadOpen)
        {
            if (!Check(_uploadList->Reset(_frames[_frame].UploadAllocator.Get(), nullptr), "upload list Reset"))
                return nullptr;
            _uploadOpen = true;
        }
        return _uploadList.Get();
    }

    bool RendererDX12::FlushUploads()
    {
        if (!_uploadOpen)
            return true;
        _uploadOpen = false;
        if (!Check(_uploadList->Close(), "upload list Close"))
            return false;
        ID3D12CommandList* lists[] = { _uploadList.Get() };
        _commandQueue->ExecuteCommandLists(1, lists);
        return true;
    }

    bool RendererDX12::CreateStaticBuffer(const void* data, size_t size, D3D12_RESOURCE_STATES state, const wchar_t* name, ComPtr<ID3D12Resource>& buffer)
    {
        ArenaSlice staging;
        ID3D12GraphicsCommandList* list = nullptr;
        if (!CreateBufferResource(_device.Get(), D3D12_HEAP_TYPE_DEFAULT, size, D3D12_RESOURCE_STATE_COMMON, buffer)
            || !AllocateStaging(size, 16, staging) || !(list = UploadList()))
            return false;
        buffer->SetName(name);
        std::memcpy(staging.Cpu, data, size);
        list->CopyBufferRegion(buffer.Get(), 0, staging.Resource, staging.Offset, size);
        D3D12_RESOURCE_BARRIER toRead = Transition(buffer.Get(), D3D12_RESOURCE_STATE_COPY_DEST, state);
        list->ResourceBarrier(1, &toRead);
        return true;
    }

    void RendererDX12::LogFrameStats(double cpuMs)
    {
        if (!_statsEnabled)
            return;
        ++_statsFrames;
        _statsCpuMs += cpuMs;
        _statsWaitMs += _lastWaitMs;
        if (_statsFrames % 120 != 0)
            return;
        xg::Log(xg::MessageType::Info, "[Render] DX12 frame %llu: CPU %.2f ms, frame fence wait %.2f ms (average of 120), %u frames in flight",
            static_cast<unsigned long long>(_statsFrames), _statsCpuMs / 120.0, _statsWaitMs / 120.0, FrameCount);
        _statsCpuMs = 0.0;
        _statsWaitMs = 0.0;
    }

    bool RendererDX12::ResizeIfNeeded(Surface& surface, bool& skipFrame)
    {
        skipFrame = false;
        RECT rect = {};
        if (IsIconic(surface.Hwnd) || !GetClientRect(surface.Hwnd, &rect)
            || rect.right <= rect.left || rect.bottom <= rect.top)
        {
            skipFrame = true;
            return true;
        }

        const UINT width = static_cast<UINT>(rect.right - rect.left);
        const UINT height = static_cast<UINT>(rect.bottom - rect.top);
        if (width == surface.Width && height == surface.Height)
            return true;

        if (!WaitForGPU())
            return false;
        ReleaseRenderTargets(surface);
        if (!Check(surface.SwapChain->ResizeBuffers(FrameCount, width, height, BackBufferFormat, 0), "ResizeBuffers"))
            return false;
        surface.Width = width;
        surface.Height = height;
        surface.FrameIndex = surface.SwapChain->GetCurrentBackBufferIndex();
        return CreateRenderTargets(surface);
    }

    void RendererDX12::RecordUI(Surface& surface)
    {
        if (surface.Commands.empty() || surface.Vertices.empty() || surface.Indices.empty())
            return;
        if (surface.Display[2] <= 0.0f || surface.Display[3] <= 0.0f)
            return;
        const UINT64 vertexBytes = surface.Vertices.size() * sizeof(UIVertex);
        const UINT64 indexBytes = surface.Indices.size() * sizeof(uint16_t);
        ArenaSlice vertices;
        ArenaSlice indices;
        if (!AllocateFrame(vertexBytes, 16, vertices) || !AllocateFrame(indexBytes, 16, indices))
            return;
        std::memcpy(vertices.Cpu, surface.Vertices.data(), static_cast<size_t>(vertexBytes));
        std::memcpy(indices.Cpu, surface.Indices.data(), static_cast<size_t>(indexBytes));
        GpuEvent event(_commandList.Get(), "UI");

        const float left = surface.Display[0];
        const float right = surface.Display[0] + surface.Display[2];
        const float top = surface.Display[1];
        const float bottom = surface.Display[1] + surface.Display[3];
        const float projection[4][4] =
        {
            { 2.0f / (right - left),           0.0f,                            0.0f, 0.0f },
            { 0.0f,                            2.0f / (top - bottom),           0.0f, 0.0f },
            { 0.0f,                            0.0f,                            0.5f, 0.0f },
            { (right + left) / (left - right), (top + bottom) / (bottom - top), 0.5f, 1.0f },
        };

        const float viewportWidth = (std::min)(surface.Display[2] * surface.Scale[0], static_cast<float>(surface.Width));
        const float viewportHeight = (std::min)(surface.Display[3] * surface.Scale[1], static_cast<float>(surface.Height));

        D3D12_VIEWPORT viewport = { 0.0f, 0.0f, surface.Display[2] * surface.Scale[0], surface.Display[3] * surface.Scale[1], 0.0f, 1.0f };
        _commandList->RSSetViewports(1, &viewport);

        D3D12_VERTEX_BUFFER_VIEW vbv = {};
        vbv.BufferLocation = vertices.Gpu;
        vbv.SizeInBytes = static_cast<UINT>(vertexBytes);
        vbv.StrideInBytes = sizeof(UIVertex);
        _commandList->IASetVertexBuffers(0, 1, &vbv);

        D3D12_INDEX_BUFFER_VIEW ibv = {};
        ibv.BufferLocation = indices.Gpu;
        ibv.SizeInBytes = static_cast<UINT>(indexBytes);
        ibv.Format = DXGI_FORMAT_R16_UINT;
        _commandList->IASetIndexBuffer(&ibv);
        _commandList->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);

        _commandList->SetPipelineState(_uiPipeline.Get());
        _commandList->SetGraphicsRootSignature(_uiRootSignature.Get());
        _commandList->SetGraphicsRoot32BitConstants(0, 16, projection, 0);

        ID3D12DescriptorHeap* heaps[] = { _srvHeap.Get() };
        _commandList->SetDescriptorHeaps(1, heaps);

        const float blendFactor[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
        _commandList->OMSetBlendFactor(blendFactor);

        for (const UIDrawCommand& command : surface.Commands)
        {
            if (command.IndexCount == 0 || !FindTexture(command.TextureId))
                continue;

            const float minX = (std::max)(0.0f, (command.Clip.min.x - surface.Display[0]) * surface.Scale[0]);
            const float minY = (std::max)(0.0f, (command.Clip.min.y - surface.Display[1]) * surface.Scale[1]);
            const float maxX = (std::min)(viewportWidth, (command.Clip.max.x - surface.Display[0]) * surface.Scale[0]);
            const float maxY = (std::min)(viewportHeight, (command.Clip.max.y - surface.Display[1]) * surface.Scale[1]);
            if (maxX <= minX || maxY <= minY)
                continue;

            const D3D12_RECT scissor = { static_cast<LONG>(minX), static_cast<LONG>(minY), static_cast<LONG>(maxX), static_cast<LONG>(maxY) };
            _commandList->RSSetScissorRects(1, &scissor);

            _commandList->SetGraphicsRootDescriptorTable(1, TextureSrv(command.TextureId));
            _commandList->DrawIndexedInstanced(command.IndexCount, 1, command.IndexOffset, static_cast<INT>(command.VertexOffset), 0);
        }
    }

    void RendererDX12::RecordSurface(Surface& surface)
    {
        GpuEvent event(_commandList.Get(), surface.Id == 0 ? "Main Window" : "Viewport Window %llu", static_cast<unsigned long long>(surface.Id));
        ID3D12Resource* backBuffer = surface.RenderTargets[surface.FrameIndex].Get();
        D3D12_RESOURCE_BARRIER toTarget = Transition(backBuffer, D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_RENDER_TARGET);
        _commandList->ResourceBarrier(1, &toTarget);

        D3D12_CPU_DESCRIPTOR_HANDLE rtvHandle = surface.RtvHeap->GetCPUDescriptorHandleForHeapStart();
        rtvHandle.ptr += static_cast<SIZE_T>(surface.FrameIndex) * _rtvDescriptorSize;
        _commandList->OMSetRenderTargets(1, &rtvHandle, FALSE, nullptr);
        _commandList->ClearRenderTargetView(rtvHandle, _clearColor, 0, nullptr);

        RecordUI(surface);

        D3D12_RESOURCE_BARRIER toPresent = Transition(backBuffer, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_PRESENT);
        _commandList->ResourceBarrier(1, &toPresent);
    }

    void RendererDX12::Render()
    {
        if (_failed)
            return;
        const auto start = std::chrono::steady_clock::now();

        if (!ResizeIfNeeded(_main, _main.Skip))
        {
            _failed = true;
            return;
        }
        if (_main.Skip)
        {
            EndFrame();
            return;
        }

        if (!Check(_commandList->Reset(_frames[_frame].Allocator.Get(), nullptr), "CommandList Reset"))
        {
            _failed = true;
            return;
        }

        RecordRenderViews();
        RecordSurface(_main);

        if (!Check(_commandList->Close(), "CommandList Close") || !FlushUploads())
        {
            _failed = true;
            return;
        }

        ID3D12CommandList* lists[] = { _commandList.Get() };
        _commandQueue->ExecuteCommandLists(1, lists);

        const HRESULT presentResult = _main.SwapChain->Present(1, 0);
        if (!Check(presentResult, "Present"))
        {
            _failed = true;
            return;
        }
        const double cpuMs = MillisecondsSince(start);
        EndFrame();
        _main.FrameIndex = _main.SwapChain->GetCurrentBackBufferIndex();
        LogFrameStats(cpuMs);
    }

    void RendererDX12::PresentSurfaceNow(Surface& surface)
    {
        if (_failed)
            return;
        bool skip = false;
        if (!ResizeIfNeeded(surface, skip) || skip)
            return;

        if (!Check(_commandList->Reset(_frames[_frame].Allocator.Get(), nullptr), "CommandList Reset (surface)"))
            return;
        RecordSurface(surface);
        if (!Check(_commandList->Close(), "CommandList Close (surface)") || !FlushUploads())
            return;

        ID3D12CommandList* lists[] = { _commandList.Get() };
        _commandQueue->ExecuteCommandLists(1, lists);
        surface.SwapChain->Present(0, 0);
        surface.FrameIndex = surface.SwapChain->GetCurrentBackBufferIndex();
    }

    void* RendererDX12::GetNativeHandle() const
    {
        return _device.Get();
    }

    RendererDX12::UITexture* RendererDX12::FindTexture(uint64_t id)
    {
        if (id == 0 || id > _textures.size())
            return nullptr;
        UITexture& texture = _textures[static_cast<size_t>(id - 1)];
        return texture.Resource ? &texture : nullptr;
    }

    void RendererDX12::UploadTextureRegion(ID3D12Resource* texture, int32_t x, int32_t y, int32_t width, int32_t height,
        const void* rgba, int32_t pitch, bool firstUpload)
    {
        const UINT rowBytes = static_cast<UINT>(width) * 4;
        const UINT rowPitch = (rowBytes + D3D12_TEXTURE_DATA_PITCH_ALIGNMENT - 1) & ~(D3D12_TEXTURE_DATA_PITCH_ALIGNMENT - 1u);

        ArenaSlice staging;
        ID3D12GraphicsCommandList* list = nullptr;
        if (!AllocateStaging(static_cast<UINT64>(rowPitch) * height, D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT, staging) || !(list = UploadList()))
            return;
        const uint8_t* source = static_cast<const uint8_t*>(rgba);
        for (int32_t row = 0; row < height; ++row)
            std::memcpy(staging.Cpu + static_cast<size_t>(row) * rowPitch, source + static_cast<size_t>(row) * pitch, rowBytes);

        if (!firstUpload)
        {
            D3D12_RESOURCE_BARRIER toCopy = Transition(texture, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COPY_DEST);
            list->ResourceBarrier(1, &toCopy);
        }

        D3D12_TEXTURE_COPY_LOCATION destination = {};
        destination.pResource = texture;
        destination.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        destination.SubresourceIndex = 0;

        D3D12_TEXTURE_COPY_LOCATION sourceLocation = {};
        sourceLocation.pResource = staging.Resource;
        sourceLocation.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        sourceLocation.PlacedFootprint.Offset = staging.Offset;
        sourceLocation.PlacedFootprint.Footprint.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        sourceLocation.PlacedFootprint.Footprint.Width = static_cast<UINT>(width);
        sourceLocation.PlacedFootprint.Footprint.Height = static_cast<UINT>(height);
        sourceLocation.PlacedFootprint.Footprint.Depth = 1;
        sourceLocation.PlacedFootprint.Footprint.RowPitch = rowPitch;

        list->CopyTextureRegion(&destination, static_cast<UINT>(x), static_cast<UINT>(y), 0, &sourceLocation, nullptr);

        D3D12_RESOURCE_BARRIER toShader = Transition(texture, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        list->ResourceBarrier(1, &toShader);
    }

    uint64_t RendererDX12::CreateUITexture(int32_t width, int32_t height, const void* rgba)
    {
        if (_failed || width <= 0 || height <= 0 || !rgba || _freeTextureSlots.empty())
            return 0;

        D3D12_HEAP_PROPERTIES heap = {};
        heap.Type = D3D12_HEAP_TYPE_DEFAULT;

        D3D12_RESOURCE_DESC desc = {};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        desc.Width = static_cast<UINT64>(width);
        desc.Height = static_cast<UINT>(height);
        desc.DepthOrArraySize = 1;
        desc.MipLevels = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;

        ComPtr<ID3D12Resource> resource;
        if (!Check(_device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
            D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&resource)), "CreateCommittedResource (UI texture)"))
            return 0;
        resource->SetName(L"UI Texture");
        const UINT srvIndex = AllocateSrv();
        if (srvIndex == UINT_MAX)
            return 0;

        UploadTextureRegion(resource.Get(), 0, 0, width, height, rgba, width * 4, true);

        const UINT slot = _freeTextureSlots.back();
        _freeTextureSlots.pop_back();

        D3D12_SHADER_RESOURCE_VIEW_DESC srv = {};
        srv.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        srv.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        srv.Texture2D.MipLevels = 1;
        srv.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;

        _device->CreateShaderResourceView(resource.Get(), &srv, SrvCpu(srvIndex));

        UITexture& texture = _textures[slot];
        texture.Resource = resource;
        texture.Srv = srvIndex;
        texture.Width = width;
        texture.Height = height;
        return static_cast<uint64_t>(slot) + 1;
    }

    bool RendererDX12::SupportsTextureFormat(TextureFormat format) const
    {
        switch (format)
        {
        case TextureFormat::RGBA8:
        case TextureFormat::BC1:
        case TextureFormat::BC3:
        case TextureFormat::BC4:
        case TextureFormat::BC5:
            return true;
        default:
            return false;
        }
    }

    uint64_t RendererDX12::CreateTexture(const TextureDesc* desc, const TextureMip* mips)
    {
        if (_failed || !desc || !mips || desc->Width <= 0 || desc->Height <= 0 || desc->MipCount <= 0 || desc->MipCount > 16
            || _freeTextureSlots.empty() || !SupportsTextureFormat(desc->Format))
            return 0;

        const bool srgb = (static_cast<uint32_t>(desc->Flags) & static_cast<uint32_t>(TextureFlags::SRGB)) != 0;
        DXGI_FORMAT storage = DXGI_FORMAT_R8G8B8A8_UNORM;
        DXGI_FORMAT view = srgb ? DXGI_FORMAT_R8G8B8A8_UNORM_SRGB : DXGI_FORMAT_R8G8B8A8_UNORM;
        switch (desc->Format)
        {
        case TextureFormat::BC1:
            storage = DXGI_FORMAT_BC1_UNORM;
            view = srgb ? DXGI_FORMAT_BC1_UNORM_SRGB : DXGI_FORMAT_BC1_UNORM;
            break;
        case TextureFormat::BC3:
            storage = DXGI_FORMAT_BC3_UNORM;
            view = srgb ? DXGI_FORMAT_BC3_UNORM_SRGB : DXGI_FORMAT_BC3_UNORM;
            break;
        case TextureFormat::BC4:
            storage = view = DXGI_FORMAT_BC4_UNORM;
            break;
        case TextureFormat::BC5:
            storage = view = DXGI_FORMAT_BC5_UNORM;
            break;
        default:
            break;
        }

        D3D12_HEAP_PROPERTIES heap = {};
        heap.Type = D3D12_HEAP_TYPE_DEFAULT;
        D3D12_RESOURCE_DESC resourceDesc = {};
        resourceDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        resourceDesc.Width = static_cast<UINT64>(desc->Width);
        resourceDesc.Height = static_cast<UINT>(desc->Height);
        resourceDesc.DepthOrArraySize = 1;
        resourceDesc.MipLevels = static_cast<UINT16>(desc->MipCount);
        resourceDesc.Format = storage;
        resourceDesc.SampleDesc.Count = 1;
        resourceDesc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;

        ComPtr<ID3D12Resource> resource;
        if (!Check(_device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &resourceDesc,
            D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&resource)), "CreateCommittedResource (texture)"))
            return 0;
        resource->SetName(L"Texture");

        const UINT mipCount = static_cast<UINT>(desc->MipCount);
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT layouts[16] = {};
        UINT rowCounts[16] = {};
        UINT64 rowSizes[16] = {};
        UINT64 total = 0;
        _device->GetCopyableFootprints(&resourceDesc, 0, mipCount, 0, layouts, rowCounts, rowSizes, &total);

        ArenaSlice staging;
        ID3D12GraphicsCommandList* list = nullptr;
        const UINT srvIndex = AllocateSrv();
        if (srvIndex == UINT_MAX)
            return 0;
        if (!AllocateStaging(total, D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT, staging) || !(list = UploadList()))
        {
            RetireSrv(srvIndex);
            return 0;
        }
        uint8_t* mapped = staging.Cpu;
        for (UINT mip = 0; mip < mipCount; ++mip)
        {
            const TextureMip& source = mips[mip];
            const uint64_t rowBytes = (std::min)(static_cast<uint64_t>(rowSizes[mip]), static_cast<uint64_t>(source.RowPitch));
            for (UINT row = 0; row < rowCounts[mip]; ++row)
            {
                const uint64_t offset = static_cast<uint64_t>(row) * source.RowPitch;
                if (!source.Data || offset + rowBytes > source.Size)
                    break;
                std::memcpy(mapped + layouts[mip].Offset + static_cast<uint64_t>(row) * layouts[mip].Footprint.RowPitch,
                    static_cast<const uint8_t*>(source.Data) + offset, static_cast<size_t>(rowBytes));
            }
        }
        for (UINT mip = 0; mip < mipCount; ++mip)
        {
            D3D12_TEXTURE_COPY_LOCATION destination = {};
            destination.pResource = resource.Get();
            destination.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            destination.SubresourceIndex = mip;
            D3D12_TEXTURE_COPY_LOCATION sourceLocation = {};
            sourceLocation.pResource = staging.Resource;
            sourceLocation.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            sourceLocation.PlacedFootprint = layouts[mip];
            sourceLocation.PlacedFootprint.Offset += staging.Offset;
            list->CopyTextureRegion(&destination, 0, 0, 0, &sourceLocation, nullptr);
        }
        D3D12_RESOURCE_BARRIER toShader = Transition(resource.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        list->ResourceBarrier(1, &toShader);

        const UINT slot = _freeTextureSlots.back();
        _freeTextureSlots.pop_back();
        D3D12_SHADER_RESOURCE_VIEW_DESC srv = {};
        srv.Format = view;
        srv.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        srv.Texture2D.MipLevels = mipCount;
        srv.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        _device->CreateShaderResourceView(resource.Get(), &srv, SrvCpu(srvIndex));

        UITexture& texture = _textures[slot];
        texture.Resource = resource;
        texture.Srv = srvIndex;
        texture.Width = desc->Width;
        texture.Height = desc->Height;
        texture.Sampled = true;
        return static_cast<uint64_t>(slot) + 1;
    }

    void RendererDX12::DestroyTexture(uint64_t id)
    {
        if (id == 0 || id == _whiteTexture)
            return;
        for (RenderView& view : _renderViews)
            if (view.Texture == id)
                view.Texture = 0;
        DestroyUITexture(id);
    }

    void RendererDX12::UpdateUITexture(uint64_t id, int32_t x, int32_t y, int32_t width, int32_t height, const void* rgba, int32_t pitch)
    {
        UITexture* texture = FindTexture(id);
        if (!texture || texture->Sampled || !rgba || width <= 0 || height <= 0)
            return;
        if (x < 0 || y < 0 || x + width > texture->Width || y + height > texture->Height)
            return;
        UploadTextureRegion(texture->Resource.Get(), x, y, width, height, rgba, pitch, false);
    }

    void RendererDX12::DestroyUITexture(uint64_t id)
    {
        UITexture* texture = FindTexture(id);
        if (!texture || FindRenderView(id))
            return;
        Retire(std::move(texture->Resource));
        RetireSrv(texture->Srv);
        texture->Srv = UINT_MAX;
        texture->Width = 0;
        texture->Height = 0;
        texture->Sampled = false;
        _freeTextureSlots.push_back(static_cast<UINT>(id - 1));
    }

    void RendererDX12::StoreDrawList(Surface& surface, const UIDrawList* list)
    {
        surface.Vertices.clear();
        surface.Indices.clear();
        surface.Commands.clear();
        if (!list)
            return;

        if (list->Vertices && list->VertexCount)
            surface.Vertices.assign(list->Vertices, list->Vertices + list->VertexCount);
        if (list->Indices && list->IndexCount)
            surface.Indices.assign(list->Indices, list->Indices + list->IndexCount);
        if (list->Commands && list->CommandCount)
            surface.Commands.assign(list->Commands, list->Commands + list->CommandCount);

        surface.Display[0] = list->DisplayPos.x;
        surface.Display[1] = list->DisplayPos.y;
        surface.Display[2] = list->DisplaySize.x;
        surface.Display[3] = list->DisplaySize.y;
        surface.Scale[0] = list->FramebufferScale.x > 0.0f ? list->FramebufferScale.x : 1.0f;
        surface.Scale[1] = list->FramebufferScale.y > 0.0f ? list->FramebufferScale.y : 1.0f;
    }

    void RendererDX12::SubmitUI(const UIDrawList* list)
    {
        StoreDrawList(_main, list);
    }

    RendererDX12::Surface* RendererDX12::FindSurface(uint64_t id)
    {
        for (auto& surface : _surfaces)
            if (surface->Id == id)
                return surface.get();
        return nullptr;
    }

    uint64_t RendererDX12::CreateUISurface(Window& window)
    {
        if (_failed)
            return 0;
        auto surface = std::make_unique<Surface>();
        surface->Hwnd = static_cast<HWND>(window.GetNativeHandle());
        if (!surface->Hwnd || !CreateSwapChain(*surface))
            return 0;
        surface->Id = _nextSurfaceId++;
        const uint64_t id = surface->Id;
        _surfaces.push_back(std::move(surface));
        return id;
    }

    void RendererDX12::DestroyUISurface(uint64_t surface)
    {
        for (auto it = _surfaces.begin(); it != _surfaces.end(); ++it)
        {
            if ((*it)->Id != surface)
                continue;
            WaitForGPU();
            _surfaces.erase(it);
            return;
        }
    }

    void RendererDX12::SubmitUISurface(uint64_t surface, const UIDrawList* list)
    {
        if (Surface* target = FindSurface(surface))
        {
            StoreDrawList(*target, list);
            PresentSurfaceNow(*target);
        }
    }

    void RendererDX12::SetClearColor(const Color& color)
    {
        _clearColor[0] = color.r;
        _clearColor[1] = color.g;
        _clearColor[2] = color.b;
        _clearColor[3] = color.a;
    }

}
