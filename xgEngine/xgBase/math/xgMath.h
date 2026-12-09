// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgMath.h - Umbrella include for the XGE math library

#include <cstdint>
#include <cstddef>
#include <cmath>
#include <type_traits>
#include <utility>

#include "xgMathCommon.h"

// Core types
#include "xgVec2.h"
#include "xgVec3.h"
#include "xgVec4.h"
#include "xgQuat.h"
#include "xgMat4x4.h"
#include "xgMat3x3.h"
#include "xgMat2x2.h"
#include "xgTransform.h"
#include "xgTransform2D.h"
#include "xgVec2Int.h"
#include "xgVec3Int.h"
#include "xgVec4Int.h"
#include "xgVec3d.h"
#include "xgDualQuat.h"
#include "xgColor.h"
#include "xgRect.h"

// Gameplay helpers
#include "xgMotion.h"
#include "xgEasing.h"
#include "xgRandom.h"
#include "xgCurves.h"
#include "xgNoise.h"
#include "xgPack.h"
#include "xgStats.h"

// Bounds, shapes and queries
#include "xgBounds.h"
#include "xgShapes.h"
#include "xgRay.h"
#include "xgGeometry.h"
#include "xgPolygon.h"
#include "xgCamera.h"
