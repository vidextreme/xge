// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UISystemImpl.h"

// Documents in the scene: on a flat surface, or in a render texture that something shows, and the pointer's way to them.
namespace xg::ui
{
    namespace
    {
        float Dot(const float* a, const float* b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }

        void Cross(const float* a, const float* b, float* out)
        {
            const float result[3] = { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
            std::memcpy(out, result, sizeof(result));
        }

        bool Normalize(float* v)
        {
            const float length = std::sqrt(Dot(v, v));
            if (length < 1e-6f)
                return false;
            for (int i = 0; i < 3; ++i)
                v[i] /= length;
            return true;
        }

        // Where a ray meets the plane of two directions at a corner, in parts of them.
        bool MeetPlane(const float* corner, const float* across, const float* down, const float* origin, const float* direction, float& x, float& y, float& distance)
        {
            float normal[3];
            Cross(across, down, normal);
            const float facing = Dot(normal, direction);
            if (std::abs(facing) < 1e-12f)
                return false;
            const float to[3] = { corner[0] - origin[0], corner[1] - origin[1], corner[2] - origin[2] };
            distance = Dot(to, normal) / facing;
            const float at[3] = { direction[0] * distance - to[0], direction[1] * distance - to[1], direction[2] * distance - to[2] };
            const float whole = Dot(normal, normal);
            float part[3];
            Cross(at, down, part);
            x = Dot(part, normal) / whole;
            Cross(across, at, part);
            y = Dot(part, normal) / whole;
            return distance > 0.0f;
        }

        bool ToLocal(const float* m, const float* point, const float* way, float* localPoint, float* localWay)
        {
            float a[3];
            float b[3];
            float c[3];
            Cross(m + 4, m + 8, a);
            Cross(m + 8, m, b);
            Cross(m, m + 4, c);
            const float whole = Dot(m, a);
            if (std::abs(whole) < 1e-12f)
                return false;
            const float from[3] = { point[0] - m[12], point[1] - m[13], point[2] - m[14] };
            const float* axes[3] = { a, b, c };
            for (int i = 0; i < 3; ++i)
            {
                localPoint[i] = Dot(from, axes[i]) / whole;
                localWay[i] = Dot(way, axes[i]) / whole;
            }
            return true;
        }
    }

    UIRenderList ListOf(const DrawTarget& target)
    {
        UIRenderList list = {};
        list.Size = sizeof(UIRenderList);
        list.PrimitiveCount = static_cast<uint32_t>(target.Primitives.size());
        list.TransformCount = static_cast<uint32_t>(target.Transforms.size());
        list.ClipCount = static_cast<uint32_t>(target.Clips.size());
        list.TextureCount = static_cast<uint32_t>(target.Textures.size());
        list.Primitives = target.Primitives.data();
        list.Transforms = target.Transforms.data();
        list.Clips = target.Clips.data();
        list.Textures = target.Textures.data();
        return list;
    }

    void UISystemImpl::SetSurface(uint32_t document, const UISurfaceDesc* surface)
    {
        Document* found = FindDocument(document);
        if (!found || !surface || surface->Size < sizeof(UISurfaceDesc))
            return;
        if (found->Surface.Size == 0 || found->Surface.Texture.Hi != surface->Texture.Hi || found->Surface.Texture.Lo != surface->Texture.Lo)
        {
            char text[ResourceIDTextCapacity] = {};
            const ResourceID id = { surface->Texture, {} };
            if (!IsZero(surface->Texture))
                FormatResourceID(&id, text, ResourceIDTextCapacity);
            found->SurfaceTexture = text;
            found->MarkDraw();
        }
        found->Surface = *surface;
    }

    uint32_t UISystemImpl::SetArea(uint32_t moduleId, uint32_t id, const UIAreaDesc* desc)
    {
        if (!desc || desc->Size < sizeof(UIAreaDesc))
        {
            std::erase_if(_areas, [id](const Area& entry) { return entry.Id == id; });
            return 0;
        }
        const auto found = std::find_if(_areas.begin(), _areas.end(), [id](const Area& entry) { return entry.Id == id; });
        if (found == _areas.end() && id != 0)
            return 0;
        Area& area = found != _areas.end() ? *found : _areas.emplace_back();
        if (area.Id == 0)
            area.Id = ++_nextId;
        area.Module = moduleId;
        area.Desc = *desc;
        area.Desc.Vertices = nullptr;
        area.Desc.Indices = nullptr;
        if (desc->Vertices && desc->Indices)
        {
            area.Vertices.assign(desc->Vertices, desc->Vertices + static_cast<size_t>(desc->VertexCount) * 5);
            area.Indices.assign(desc->Indices, desc->Indices + desc->IndexCount / 3 * 3);
            if (std::any_of(area.Indices.begin(), area.Indices.end(), [&](uint32_t index) { return index >= desc->VertexCount; }))
                area.Indices.clear();
        }
        else if (desc->IndexCount == 0)
        {
            area.Vertices.clear();
            area.Indices.clear();
        }
        return area.Id;
    }

    void UISystemImpl::SetPointerSource(UIPointerSource source, const float* origin, const float* direction, bool pressed)
    {
        _pointerSource = source;
        _rayPressed = pressed;
        if (origin && direction)
        {
            std::memcpy(_rayOrigin, origin, sizeof(_rayOrigin));
            std::memcpy(_rayDirection, direction, sizeof(_rayDirection));
        }
    }

    UISurfacePlace UISystemImpl::PlaceOf(const Document& document)
    {
        const UISurfaceDesc& surface = document.Surface;
        const float metres = 1.0f / (std::max)(surface.PixelsPerMetre, 1e-3f);
        UISurfacePlace place = {};
        place.Size = sizeof(UISurfacePlace);
        uint32_t flags = 0;
        if (document.Has(UIDocumentFlags::DoubleSided))
            flags |= static_cast<uint32_t>(UISurfaceFlags::DoubleSided);
        if (document.Has(UIDocumentFlags::AlwaysOnTop))
            flags |= static_cast<uint32_t>(UISurfaceFlags::AlwaysOnTop);
        if (document.Has(UIDocumentFlags::AffectedByPost))
            flags |= static_cast<uint32_t>(UISurfaceFlags::AffectedByPost);
        if (document.Has(UIDocumentFlags::FaceCamera))
            flags |= static_cast<uint32_t>(UISurfaceFlags::FaceCamera);
        place.Flags = static_cast<UISurfaceFlags>(flags);
        place.Width = surface.Width * surface.PixelsPerMetre;
        place.Height = surface.Height * surface.PixelsPerMetre;
        const float* m = surface.ToWorld;
        for (int i = 0; i < 3; ++i)
        {
            place.ToWorld[i] = m[i] * metres;
            place.ToWorld[4 + i] = -m[4 + i] * metres;
            place.ToWorld[8 + i] = m[8 + i];
            place.ToWorld[12 + i] = m[12 + i] - m[i] * surface.Width * 0.5f + m[4 + i] * surface.Height * 0.5f;
        }
        place.ToWorld[15] = 1.0f;
        return place;
    }

    bool UISystemImpl::MeetWorld(const Document& document, const float* origin, const float* direction, bool open, SurfaceHit& hit)
    {
        const UISurfacePlace place = PlaceOf(document);
        float world[16];
        std::memcpy(world, place.ToWorld, sizeof(world));
        if (document.Has(UIDocumentFlags::FaceCamera))
            FaceEye(place, origin, world);
        float ahead[3];
        Cross(world + 4, world, ahead);
        if (!open && !document.Has(UIDocumentFlags::DoubleSided) && Dot(ahead, direction) <= 0.0f)
            return false;
        if (!MeetPlane(world + 12, world, world + 4, origin, direction, hit.X, hit.Y, hit.Distance))
            return false;
        hit.Actor = document.Surface.Actor;
        return open || (hit.X >= 0.0f && hit.Y >= 0.0f && hit.X < place.Width && hit.Y < place.Height);
    }

    bool UISystemImpl::MeetArea(const Area& area, const float* origin, const float* direction, bool open, float& u, float& v, float& distance)
    {
        const float* m = area.Desc.ToWorld;
        const bool both = area.Desc.DoubleSided != 0;
        if (area.Indices.empty())
        {
            if (area.Desc.IndexCount != 0)
                return false;
            float corner[3];
            float across[3];
            float down[3];
            for (int i = 0; i < 3; ++i)
            {
                across[i] = m[i] * area.Desc.Width;
                down[i] = -m[4 + i] * area.Desc.Height;
                corner[i] = m[12 + i] - (across[i] + down[i]) * 0.5f;
            }
            float ahead[3];
            Cross(down, across, ahead);
            if (!open && !both && Dot(ahead, direction) <= 0.0f)
                return false;
            return MeetPlane(corner, across, down, origin, direction, u, v, distance) && (open || (u >= 0.0f && v >= 0.0f && u < 1.0f && v < 1.0f));
        }
        float from[3];
        float way[3];
        if (!ToLocal(m, origin, direction, from, way))
            return false;
        bool found = false;
        distance = 0.0f;
        for (size_t i = 0; i + 2 < area.Indices.size(); i += 3)
        {
            const float* a = &area.Vertices[static_cast<size_t>(area.Indices[i]) * 5];
            const float* b = &area.Vertices[static_cast<size_t>(area.Indices[i + 1]) * 5];
            const float* c = &area.Vertices[static_cast<size_t>(area.Indices[i + 2]) * 5];
            const float ab[3] = { b[0] - a[0], b[1] - a[1], b[2] - a[2] };
            const float ac[3] = { c[0] - a[0], c[1] - a[1], c[2] - a[2] };
            float x = 0.0f;
            float y = 0.0f;
            float t = 0.0f;
            if (!MeetPlane(a, ab, ac, from, way, x, y, t) || x < 0.0f || y < 0.0f || x + y > 1.0f || (found && t >= distance))
                continue;
            found = true;
            distance = t;
            u = a[3] + (b[3] - a[3]) * x + (c[3] - a[3]) * y;
            v = a[4] + (b[4] - a[4]) * x + (c[4] - a[4]) * y;
        }
        u -= std::floor(u);
        v -= std::floor(v);
        return found;
    }

    std::vector<UISystemImpl::SurfaceHit> UISystemImpl::Meet(const float* origin, const float* direction, uint32_t only) const
    {
        std::vector<SurfaceHit> hits;
        for (Document* document : Sorted())
        {
            if (!document->Shown() || document->Desc.View != 0 || document->Surface.Size == 0 || document->Width() <= 0.0f || (only != 0 && document->Id() != only))
                continue;
            SurfaceHit hit;
            hit.On = document;
            if (document->Has(UIDocumentFlags::World))
            {
                if (MeetWorld(*document, origin, direction, only != 0, hit))
                    hits.push_back(hit);
            }
            else if (document->Has(UIDocumentFlags::Texture))
                for (const Area& area : _areas)
                    if (area.Desc.Texture.Hi == document->Surface.Texture.Hi && area.Desc.Texture.Lo == document->Surface.Texture.Lo
                        && MeetArea(area, origin, direction, only != 0, hit.X, hit.Y, hit.Distance))
                    {
                        hit.X *= document->Width() * document->Scale();
                        hit.Y *= document->Height() * document->Scale();
                        hit.Actor = area.Desc.Actor;
                        hits.push_back(hit);
                    }
        }
        std::stable_sort(hits.begin(), hits.end(), [](const SurfaceHit& a, const SurfaceHit& b) { return a.Distance < b.Distance; });
        return hits;
    }

    bool UISystemImpl::Raycast(const float* origin, const float* direction, float maxDistance, UIRayHit* hit)
    {
        float way[3] = { direction[0], direction[1], direction[2] };
        if (!Normalize(way))
            return false;
        for (const SurfaceHit& found : Meet(origin, way))
        {
            if (maxDistance > 0.0f && found.Distance > maxDistance)
                return false;
            found.On->Refresh();
            const Element* element = found.On->HitTest(found.X, found.Y, false);
            if (!element && found.On->Has(UIDocumentFlags::World) == false)
                continue;
            if (hit)
            {
                *hit = {};
                hit->Document = found.On->Id();
                hit->Element = element ? element->Id : 0;
                for (int i = 0; i < 3; ++i)
                    hit->Point[i] = origin[i] + way[i] * found.Distance;
                hit->Distance = found.Distance;
                hit->X = found.X / found.On->Scale();
                hit->Y = found.Y / found.On->Scale();
            }
            return true;
        }
        return false;
    }

    bool UISystemImpl::PointerRay(float x, float y, float* origin, float* direction) const
    {
        if (_pointerSource == UIPointerSource::Ray)
        {
            std::memcpy(origin, _rayOrigin, sizeof(_rayOrigin));
            std::memcpy(direction, _rayDirection, sizeof(_rayDirection));
            return Normalize(direction);
        }
        UICamera camera = {};
        if (!_scene || !_scene->GetCamera(&camera) || _primarySize[0] <= 0.0f || _primarySize[1] <= 0.0f)
            return false;
        float right[3];
        float up[3];
        Cross(camera.Up, camera.Forward, right);
        if (!Normalize(right) || !Normalize(camera.Forward))
            return false;
        Cross(camera.Forward, right, up);
        const float aspect = _primarySize[0] / _primarySize[1];
        const float tangent = std::tan(camera.FieldOfView * 0.5f) / (camera.FovAxis == 1 ? aspect : 1.0f);
        const float reach = camera.OrthographicSize > 0.0f ? camera.OrthographicSize : tangent;
        const float across = (x / _primarySize[0] * 2.0f - 1.0f) * reach * aspect;
        const float above = (1.0f - y / _primarySize[1] * 2.0f) * reach;
        for (int i = 0; i < 3; ++i)
        {
            const float aside = right[i] * across + up[i] * above;
            origin[i] = camera.Eye[i] + (camera.OrthographicSize > 0.0f ? aside : 0.0f);
            direction[i] = camera.Forward[i] + (camera.OrthographicSize > 0.0f ? 0.0f : aside);
        }
        return Normalize(direction);
    }

    bool UISystemImpl::PointScene(float x, float y, float wheelX, float wheelY, uint32_t buttons, bool inside, bool extend)
    {
        const bool any = std::any_of(_documents.begin(), _documents.end(), [](const auto& document) { return document->OnSurface(); });
        if (!any && _scenePointer.HoverDocument == 0 && _scenePointer.PressDocument == 0)
        {
            _scenePointer.Buttons = buttons;
            return false;
        }
        float origin[3];
        float direction[3];
        SurfaceHit at;
        const uint32_t held = _scenePointer.PressDocument;
        if ((inside || held != 0) && PointerRay(x, y, origin, direction))
            for (const SurfaceHit& hit : Meet(origin, direction, held))
            {
                if (held == 0)
                {
                    const UISurfaceDesc& surface = hit.On->Surface;
                    if (hit.On->Has(UIDocumentFlags::NoInput) || (surface.MaxDistance > 0.0f && hit.Distance > surface.MaxDistance) || !hit.On->HitTest(hit.X, hit.Y, true))
                        continue;
                    if (surface.BlockedBy != 0 && !hit.On->Has(UIDocumentFlags::AlwaysOnTop) && _scene
                        && _scene->IsBlocked(origin, direction, hit.Distance, surface.BlockedBy, hit.Actor))
                        break;
                }
                at = hit;
                break;
            }
        std::vector<Document*> documents;
        if (at.On)
            documents.push_back(at.On);
        const bool over = Point(_scenePointer, documents, at.X, at.Y, wheelX, wheelY, buttons, at.On != nullptr, extend);
        if (Document* released = held != 0 && _scenePointer.PressDocument == 0 ? FindDocument(held) : nullptr; released && !released->Typing())
            released->SetFocus(nullptr, false);
        return over || _scenePointer.PressDocument != 0;
    }

    uint64_t UISystemImpl::TargetOf(const Document& document)
    {
        if (!document.OnSurface() || document.Desc.View != 0)
            return document.Desc.View;
        if (document.Has(UIDocumentFlags::World))
            return WorldTarget | document.Id();
        return TextureTarget | (document.Surface.Size != 0 ? FindImage(document.SurfaceTexture).Texture : 0);
    }

    void UISystemImpl::SendSurfaces(Renderer& renderer)
    {
        std::vector<Placed> placed;
        std::vector<uint64_t> textures;
        for (const auto& view : _views)
        {
            if (view->Target.Primitives.empty())
                continue;
            if ((view->Id & WorldTarget) != 0)
            {
                const Document* document = FindDocument(static_cast<uint32_t>(view->Id));
                if (!document || !document->Shown() || document->Surface.Size == 0)
                    continue;
                Placed now = { document->Id(), PlaceOf(*document) };
                now.Place.Layer = _scene ? _scene->GetLayer(document->Surface.Actor) : 0;
                const auto before = std::find_if(_placed.begin(), _placed.end(), [&](const Placed& entry) { return entry.Document == now.Document; });
                const bool fresh = before == _placed.end() || view->Drawn;
                const UIRenderList list = ListOf(view->Target);
                if (fresh || std::memcmp(&before->Place, &now.Place, sizeof(UISurfacePlace)) != 0)
                    renderer.SetUISurface(now.Document, fresh ? &list : nullptr, &now.Place);
                placed.push_back(now);
            }
            else if ((view->Id & TextureTarget) != 0)
            {
                const uint64_t texture = view->Id & ~TextureTarget;
                if (texture == 0)
                    continue;
                if (view->Drawn || std::find(_sentTextures.begin(), _sentTextures.end(), texture) == _sentTextures.end())
                    SubmitTo(renderer, *view, texture, view->Width, view->Height);
                textures.push_back(texture);
            }
        }
        for (const Placed& before : _placed)
            if (std::none_of(placed.begin(), placed.end(), [&](const Placed& entry) { return entry.Document == before.Document; }))
                renderer.SetUISurface(before.Document, nullptr, nullptr);
        for (uint64_t before : _sentTextures)
            if (std::find(textures.begin(), textures.end(), before) == textures.end())
                renderer.SetRenderViewUI(before, nullptr);
        _placed = std::move(placed);
        _sentTextures = std::move(textures);
    }
}
