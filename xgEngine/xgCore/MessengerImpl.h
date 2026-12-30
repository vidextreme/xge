// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgMessenger.h"

namespace xg
{
    class ScriptTree;
    class DispatchGraphImpl;

    class MessengerImpl : public Messenger
    {        
        XG_DECLARE_SUBSYSTEM(MessengerImpl, Messenger)
    public:
        explicit MessengerImpl(ScriptTree* tree);

        void Send(const ScriptMessage& msg, const Route& route) override;
        void SendToAll(const ScriptMessage& msg) override;

        // While set, messages to a module in another group than the running one wait for that group.
        void SetDispatch(DispatchGraphImpl* dispatch) { _dispatch = dispatch; }

    private:
        ScriptTree* _tree;
        DispatchGraphImpl* _dispatch = nullptr;

        void Deliver(const ScriptMessage& msg, ScriptModule* receiver);

        void RouteDirect(const ScriptMessage& msg, const Route& route);
        void RouteChildren(const ScriptMessage& msg, const Route& route);
        void RouteParents(const ScriptMessage& msg, const Route& route);
        void RouteSiblings(const ScriptMessage& msg, const Route& route);
        void RouteFiltered(const ScriptMessage& msg, const Route& route);
    };
}
