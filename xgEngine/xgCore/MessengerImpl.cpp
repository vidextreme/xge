// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"

#include "MessengerImpl.h"
#include "DispatchGraphImpl.h"
#include "ScriptTree.h"
#include "xgScriptModule.h"

namespace xg
{
    MessengerImpl::MessengerImpl(ScriptTree* tree)
        : _tree(tree)
    {}

    void MessengerImpl::Deliver(const ScriptMessage& msg, ScriptModule* receiver)
    {
        if (!_dispatch || !_dispatch->Defer(msg, receiver))
            receiver->OnMessage(msg);
    }

    void MessengerImpl::Send(const ScriptMessage& msg, const Route& route)
    {
        if (msg.SourceID == UnassignedID)
        {
            xg::Log(MessageType::Warning, "Messenger::Send [type:%s] SourceID is unassigned. Message will be ignored.", msg.TypeName);
            return;
        }

        if (route.Type != RouteType::Filtered && !route.Id)
        {
            xg::Log(MessageType::Warning, "Messenger::Send [type:%s] the route has no module id. Message will be ignored.", msg.TypeName);
            return;
        }

        switch (route.Type)
        {
        case RouteType::Direct:    RouteDirect(msg, route);    break;
        case RouteType::Children:  RouteChildren(msg, route);  break;
        case RouteType::Parents:   RouteParents(msg, route);   break;
        case RouteType::Siblings:  RouteSiblings(msg, route);  break;
        case RouteType::Filtered:  RouteFiltered(msg, route);  break;
        }
    }

    void MessengerImpl::SendToAll(const ScriptMessage& msg)
    {
        if (msg.SourceID == UnassignedID)
        {
            xg::Log(MessageType::Warning, "Messenger::SendToAll [type:%s] SourceID is unassigned. Message will be ignored.", msg.TypeName);
            return;
        }

        _tree->ForEachModule([&](ScriptModule* m) {
            if(m && m->GetModuleId() != msg.SourceID)
                Deliver(msg, m);
            });
    }

    // -------------------------------------------------------------------------
    // Direct
    // -------------------------------------------------------------------------
    void MessengerImpl::RouteDirect(const ScriptMessage& msg, const Route& route)
    {
        ScriptModule* m = _tree->FindModuleById(route.Id);
        if (m && m->GetModuleId() != msg.SourceID)
            Deliver(msg, m);
    }

    // -------------------------------------------------------------------------
    // Children (subtree)
    // -------------------------------------------------------------------------
    void MessengerImpl::RouteChildren(const ScriptMessage& msg, const Route& route)
    {
        ScriptModule* rootModule = _tree->FindModuleById(route.Id);
        ScriptNode* node = rootModule ? _tree->FindNode(rootModule) : nullptr;

        if (!node)
            return;

        _tree->ForEachModuleRecursive(node, [&](ScriptModule* m) {
            if (m && m->GetModuleId() != msg.SourceID)
                Deliver(msg, m);
            });
    }

    // -------------------------------------------------------------------------
    // Parents (bubble upward)
    // -------------------------------------------------------------------------
    void MessengerImpl::RouteParents(const ScriptMessage& msg, const Route& route)
    {
        ScriptNode* node = _tree->FindNode(_tree->FindModuleById(route.Id));
        if (!node)
            return;

        int depth = 0;

        while (node->GetParent() &&
            (route.DepthLimit < 0 || depth < route.DepthLimit))
        {
            node = node->GetParent();
            ScriptModule* parent = node->GetModule();
            if (parent && parent->GetModuleId() != msg.SourceID)
                Deliver(msg, parent);
            depth++;
        }
    }

    // -------------------------------------------------------------------------
    // Siblings (strict lateral)
    // -------------------------------------------------------------------------
    void MessengerImpl::RouteSiblings(const ScriptMessage& msg, const Route& route)
    {
        ScriptModule* module = _tree->FindModuleById(route.Id);
        if (!module)
            return;

        ScriptNode* node = _tree->FindNode(module);
        if (!node)
            return;

        _tree->ForEachSibling(node, [&](ScriptModule* m) {
            if (m && m->GetModuleId() != msg.SourceID)
                Deliver(msg, m);
            });
    }

    // -------------------------------------------------------------------------
    // Filtered
    // -------------------------------------------------------------------------
    void MessengerImpl::RouteFiltered(const ScriptMessage& msg, const Route& route)
    {
        if (!route.Predicate)
            return;

        _tree->ForEachModule([&](ScriptModule* m) {
            if (m && m->GetModuleId() != msg.SourceID && route.Predicate(m))
                Deliver(msg, m);
            });

    }
}
