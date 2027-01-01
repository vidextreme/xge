#pragma once
#include "xgSceneNode.h"
#include "xgNodeTraits.h"
#include "xgVec3.h"
#include "xgQuat.h"
#include "xgVec4.h"
#include "xgMat4x4.h"
#include "xgTransform.h"

namespace xg
{
    struct SceneNodeMixinBase
    {
        SceneNode* Owner = nullptr;
    };


    //
    // ------------------------------------------------------------
    // Built-in mixins (engine-level)
    // ------------------------------------------------------------
    //

    struct SceneNodeHierarchy : SceneNodeMixinBase
    {
        static constexpr SceneNodeFlags Mask = SceneNode_Hierarchy;

        SceneNodeHierarchy* Parent = nullptr;
        SceneNodeHierarchy* FirstChild = nullptr;
        SceneNodeHierarchy* NextSibling = nullptr;
        SceneNodeHierarchy* LastChild = nullptr;
        SceneNodeHierarchy* PrevSibling = nullptr;
    };

    // What the actor is (NodeTraits, with Active as two of its bits) and the one layer it is on, 0 to 31.
    struct SceneNodeTraits : SceneNodeMixinBase
    {
        static constexpr SceneNodeFlags Mask = SceneNode_Traits;

        NodeTraits Traits = NodeTraits::None;
        uint32_t Layer = 0;
    };

    struct SceneNodeMetadata : SceneNodeMixinBase
    {
        static constexpr SceneNodeFlags Mask = SceneNode_Metadata;

        const char* Name = nullptr;
        const char* Tag = nullptr;
    };

    struct SceneNodeConstraints : SceneNodeMixinBase
    {
        static constexpr SceneNodeFlags Mask = SceneNode_Constraints;

        bool Locked = false;
    };


    //
    // ------------------------------------------------------------
    // User-defined mixins (example pattern)
    //
    // Users define their own mixins using XG_DEFINE_USER_FLAG(n)
    //
    // Example:
    //
    //     struct SceneNodeLight
    //     {
    //         static constexpr SceneNodeFlags Mask = XG_DEFINE_USER_FLAG(1);
    //
    //         float Intensity = 1.0f;
    //         float Range     = 10.0f;
    //     };
    //
    // ------------------------------------------------------------
    //

} // namespace xg
