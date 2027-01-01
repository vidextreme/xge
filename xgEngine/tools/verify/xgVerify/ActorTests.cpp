// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Actors: Active down the tree, traits and layers.

#include <vector>
#include "SceneRig.h"
#include "Verify.h"

using namespace verify;
using namespace xg;

namespace
{
    struct ActiveLog
    {
        std::vector<std::pair<ActorID, bool>> Changes;

        static void OnChange(void* user, ActorID id, bool active) { static_cast<ActiveLog*>(user)->Changes.emplace_back(id, active); }
    };

    constexpr NodeTraits ProjectTrait = static_cast<NodeTraits>(1u << 8);
    constexpr NodeTraits LastTrait = static_cast<NodeTraits>(1u << 31);

    void TestActive(SceneRig& rig)
    {
        SceneGraph& graph = rig.Graph();
        ActorRegistry& actors = graph.GetRegistry();
        ActiveLog log;
        actors.AddActiveListener(rig.ModuleId(), ActiveLog::OnChange, &log);

        SceneNode* root = rig.CreateActor(0, 0, 0);
        SceneNode* middle = rig.CreateActor(0, 0, 0);
        SceneNode* leaf = rig.CreateActor(0, 0, 0);
        graph.SetParent(middle, root);
        graph.SetParent(leaf, middle);
        XG_VERIFY("new actors are active", graph.IsActiveSelf(root->Id) && graph.IsActiveInHierarchy(leaf->Id) && log.Changes.empty());

        const uint64_t version = graph.GetVersion();
        const uint64_t traits = graph.GetTraitsVersion();
        XG_VERIFY("turning the root off works", graph.SetActive(root->Id, false));
        XG_VERIFY("it reaches every child and keeps their own flag", !graph.IsActiveInHierarchy(leaf->Id) && !graph.IsActiveInHierarchy(middle->Id)
            && graph.IsActiveSelf(leaf->Id) && !graph.IsActiveSelf(root->Id));
        XG_VERIFY("each change is told once, parents first", log.Changes.size() == 3 && log.Changes[0] == std::make_pair(root->Id, false)
            && log.Changes[1] == std::make_pair(middle->Id, false) && log.Changes[2] == std::make_pair(leaf->Id, false));
        XG_VERIFY("Active counts as a tree change, not as a trait change", graph.GetVersion() != version && graph.GetTraitsVersion() == traits);

        log.Changes.clear();
        graph.SetActive(root->Id, false);
        graph.SetActive(middle->Id, false);
        XG_VERIFY("nothing new is told", log.Changes.empty());
        graph.SetActive(root->Id, true);
        XG_VERIFY("an inactive child stays inactive", log.Changes.size() == 1 && graph.IsActiveInHierarchy(root->Id) && !graph.IsActiveInHierarchy(leaf->Id));
        graph.SetActive(middle->Id, true);
        XG_VERIFY("and comes back with its own", graph.IsActiveInHierarchy(middle->Id) && graph.IsActiveInHierarchy(leaf->Id));

        graph.SetActive(root->Id, false);
        log.Changes.clear();
        graph.SetParent(leaf, nullptr);
        XG_VERIFY("leaving an inactive parent activates", graph.IsActiveInHierarchy(leaf->Id) && log.Changes.size() == 1);
        graph.SetParent(leaf, root);
        XG_VERIFY("joining one deactivates", !graph.IsActiveInHierarchy(leaf->Id) && log.Changes.size() == 2);
        XG_VERIFY("an unknown actor is neither", !graph.SetActive(0, true) && !graph.IsActiveSelf(0) && !graph.IsActiveInHierarchy(0));
        actors.RemoveActiveListener(rig.ModuleId(), ActiveLog::OnChange, &log);
    }

    void TestTraits(SceneRig& rig)
    {
        SceneGraph& graph = rig.Graph();
        SceneNode* parent = rig.CreateActor(0, 0, 0);
        SceneNode* child = rig.CreateActor(0, 0, 0);
        graph.SetParent(child, parent);
        const NodeTraits both = static_cast<NodeTraits>(static_cast<uint32_t>(ProjectTrait) | static_cast<uint32_t>(LastTrait));

        XG_VERIFY("new actors have no traits", graph.GetTraits(parent->Id) == NodeTraits::None && graph.GetLayer(parent->Id) == 0);
        uint64_t version = graph.GetTraitsVersion();
        XG_VERIFY("traits are set", graph.SetTraits(parent->Id, both, both) && graph.GetTraits(parent->Id) == both && graph.GetTraitsVersion() != version);
        XG_VERIFY("children don't get them", graph.GetTraits(child->Id) == NodeTraits::None);
        version = graph.GetTraitsVersion();
        graph.SetTraits(parent->Id, both, both);
        XG_VERIFY("the same traits are no change", graph.GetTraitsVersion() == version);
        graph.SetTraits(parent->Id, ProjectTrait, NodeTraits::None);
        XG_VERIFY("the mask keeps the others", graph.GetTraits(parent->Id) == LastTrait);

        graph.SetActive(parent->Id, false);
        XG_VERIFY("Active is two of the bits", HasAny(graph.GetTraits(parent->Id), NodeTraits::Inactive) && HasAny(graph.GetTraits(child->Id), NodeTraits::InactiveInHierarchy)
            && !HasAny(graph.GetTraits(child->Id), NodeTraits::Inactive) && HasAny(graph.GetTraits(parent->Id), LastTrait));
        const NodeTraits all = static_cast<NodeTraits>(~0u);
        graph.SetTraits(parent->Id, all, NodeTraits::None);
        graph.SetTraits(child->Id, all, all);
        XG_VERIFY("SetTraits leaves Active alone", !graph.IsActiveSelf(parent->Id) && graph.IsActiveSelf(child->Id) && HasAny(graph.GetTraits(child->Id), NodeTraits::IgnoreNavigation));
        graph.SetActive(parent->Id, true);
        XG_VERIFY("and Active leaves the traits alone", graph.IsActiveInHierarchy(child->Id) && HasAny(graph.GetTraits(child->Id), ProjectTrait));
        XG_VERIFY("an unknown actor has none", !graph.SetTraits(0, all, all) && graph.GetTraits(0) == NodeTraits::None);
    }

    void TestLayers(SceneRig& rig)
    {
        SceneGraph& graph = rig.Graph();
        SceneNode* parent = rig.CreateActor(0, 0, 0);
        SceneNode* child = rig.CreateActor(0, 0, 0);
        graph.SetParent(child, parent);
        const uint64_t version = graph.GetTraitsVersion();
        XG_VERIFY("a layer is set", graph.SetLayer(parent->Id, 31) && graph.GetLayer(parent->Id) == 31 && graph.GetTraitsVersion() != version);
        XG_VERIFY("children stay on theirs", graph.GetLayer(child->Id) == 0);
        XG_VERIFY("there are 32", !graph.SetLayer(parent->Id, 32) && graph.GetLayer(parent->Id) == 31);
        XG_VERIFY("an unknown actor is on none", !graph.SetLayer(0, 1) && graph.GetLayer(0) == 0);
    }

    void TestHasTransform()
    {
        SceneRig rig({ "system.component", "data.transform" });
        SceneGraph& graph = rig.Graph();
        TransformSystem* transforms = rig.Get<TransformSystem>();
        const ActorID actor = rig.CreateActor(0, 0, 0)->Id;
        const ActorID bare = CreateNode<HierarchyNode>(graph)->Id;
        XG_VERIFY("an actor with a transform says so", HasAny(graph.GetTraits(actor), NodeTraits::HasTransform) && graph.GetTraits(bare) == NodeTraits::None);
        graph.SetTraits(actor, NodeTraits::HasTransform, NodeTraits::None);
        graph.SetTraits(bare, NodeTraits::HasTransform, NodeTraits::HasTransform);
        XG_VERIFY("it can't be set by hand", HasAny(graph.GetTraits(actor), NodeTraits::HasTransform) && graph.GetTraits(bare) == NodeTraits::None);
        graph.SetActive(actor, false);
        XG_VERIFY("an inactive actor still has it", HasAny(graph.GetTraits(actor), NodeTraits::HasTransform));
        transforms->Remove(actor);
        XG_VERIFY("without the transform it goes", graph.GetTraits(actor) == static_cast<NodeTraits>(3u) && transforms->Add(bare) && HasAny(graph.GetTraits(bare), NodeTraits::HasTransform));
    }

    void Run()
    {
        TestHasTransform();
        SceneRig rig({});
        TestActive(rig);
        TestTraits(rig);
        TestLayers(rig);
    }

    VerifyGroup _group("actors", Run);
}
