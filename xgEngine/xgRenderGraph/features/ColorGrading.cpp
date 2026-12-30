// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/ColorGrading.h"
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstring>

namespace xg {

    namespace {
        struct Matrix3
        {
            double M[3][3];

            Matrix3 operator*(const Matrix3& other) const
            {
                Matrix3 result = {};
                for (int r = 0; r < 3; ++r)
                    for (int c = 0; c < 3; ++c)
                        for (int k = 0; k < 3; ++k)
                            result.M[r][c] += M[r][k] * other.M[k][c];
                return result;
            }
        };

        constexpr Matrix3 _identity = { { { 1.0, 0.0, 0.0 }, { 0.0, 1.0, 0.0 }, { 0.0, 0.0, 1.0 } } };
        // Rec.709 with a D65 white to AP1 with the ACES white, adapted with Bradford.
        constexpr Matrix3 _rec709ToAp1 = { { { 0.6130974024, 0.3395231462, 0.0473794514 }, { 0.0701937225, 0.9163538791, 0.0134523985 }, { 0.0206155929, 0.1095697729, 0.8698146342 } } };
        constexpr Matrix3 _rec709ToXyz = { { { 0.4123907993, 0.3575843394, 0.1804807884 }, { 0.2126390059, 0.7151686788, 0.0721923154 }, { 0.0193308187, 0.1191947798, 0.9505321522 } } };
        constexpr Matrix3 _xyzToRec709 = { { { 3.2409699419, -1.5373831776, -0.4986107603 }, { -0.9692436363, 1.8759675015, 0.0415550574 }, { 0.0556300797, -0.2039769589, 1.0569715142 } } };
        constexpr Matrix3 _bradford = { { { 0.8951, 0.2664, -0.1614 }, { -0.7502, 1.7135, 0.0367 }, { 0.0389, -0.0685, 1.0296 } } };
        constexpr Matrix3 _bradfordInverse = { { { 0.9869929055, -0.1470542564, 0.1599626517 }, { 0.4323052697, 0.5183602715, 0.0492912282 }, { -0.0085286646, 0.0400428217, 0.9684866958 } } };

        constexpr double NeutralTemperature = 6500.0;
        // How far a Tint of 1 is from the black body curve, in CIE 1960 uv.
        constexpr double TintDistance = 0.05;

        // The CIE 1960 uv of a black body (Krystek 1985, 1000 K to 15000 K).
        void BlackBody(double kelvin, double& u, double& v)
        {
            u = (0.860117757 + 1.54118254e-4 * kelvin + 1.28641212e-7 * kelvin * kelvin) / (1.0 + 8.42420235e-4 * kelvin + 7.08145163e-7 * kelvin * kelvin);
            v = (0.317398726 + 4.22806245e-5 * kelvin + 4.20481691e-8 * kelvin * kelvin) / (1.0 - 2.89741816e-5 * kelvin + 1.61456053e-7 * kelvin * kelvin);
        }

        // The cone response of a white of brightness 1.
        void WhiteCones(double kelvin, double tint, double cones[3])
        {
            double u, v, nextU, nextV;
            BlackBody(kelvin, u, v);
            BlackBody(kelvin + 1.0, nextU, nextV);
            const double du = nextU - u;
            const double dv = nextV - v;
            const double length = std::sqrt(du * du + dv * dv);
            u += dv / length * tint * TintDistance;
            v -= du / length * tint * TintDistance;
            const double x = 3.0 * u / (2.0 * u - 8.0 * v + 4.0);
            const double y = 2.0 * v / (2.0 * u - 8.0 * v + 4.0);
            const double white[3] = { x / y, 1.0, (1.0 - x - y) / y };
            for (int r = 0; r < 3; ++r)
                cones[r] = _bradford.M[r][0] * white[0] + _bradford.M[r][1] * white[1] + _bradford.M[r][2] * white[2];
        }

        Matrix3 WhiteBalance(double kelvin, double tint)
        {
            double from[3], to[3];
            WhiteCones(kelvin, tint, from);
            WhiteCones(NeutralTemperature, 0.0, to);
            Matrix3 scale = {};
            for (int i = 0; i < 3; ++i)
                scale.M[i][i] = to[i] / from[i];
            return _xyzToRec709 * (_bradfordInverse * (scale * (_bradford * _rec709ToXyz)));
        }
    }

    const std::vector<XG_RenderSettingDesc>& ColorGradingSettingDescs()
    {
        constexpr uint32_t size = sizeof(XG_RenderSettingDesc);
        constexpr uint32_t mood = XG_RenderSettingInMood;
        static const std::vector<XG_RenderSettingDesc> _descs = {
            { size, XG_RenderSettingFloat, offsetof(ColorGradingSettings, Temperature), mood, "Temperature", nullptr, 2000.0f, 15000.0f },
            { size, XG_RenderSettingFloat, offsetof(ColorGradingSettings, Tint), mood, "Tint", nullptr, -1.0f, 1.0f },
            { size, XG_RenderSettingFloat4, offsetof(ColorGradingSettings, Slope), mood, "Slope", nullptr, 0.0f, 4.0f },
            { size, XG_RenderSettingFloat4, offsetof(ColorGradingSettings, Offset), mood, "Offset", nullptr, -1.0f, 1.0f },
            { size, XG_RenderSettingFloat4, offsetof(ColorGradingSettings, Power), mood, "Power", nullptr, 0.1f, 4.0f },
            { size, XG_RenderSettingFloat, offsetof(ColorGradingSettings, Saturation), mood, "Saturation", nullptr, 0.0f, 4.0f },
        };
        return _descs;
    }

    GradingConstants MakeGradingConstants(const ColorGradingSettings& settings)
    {
        GradingConstants constants = {};
        const ColorGradingSettings neutral;
        if (std::memcmp(&settings, &neutral, sizeof(settings)) == 0)
            return constants;
        const double kelvin = std::clamp(static_cast<double>(settings.Temperature), 2000.0, 15000.0);
        const double tint = std::clamp(static_cast<double>(settings.Tint), -1.0, 1.0);
        const bool balanced = kelvin == NeutralTemperature && tint == 0.0;
        const Matrix3 matrix = _rec709ToAp1 * (balanced ? _identity : WhiteBalance(kelvin, tint));
        for (int i = 0; i < 3; ++i)
        {
            for (int k = 0; k < 3; ++k)
                constants.ToGrade[i][k] = static_cast<float>(matrix.M[i][k]);
            constants.ToGrade[i][3] = (std::max)(settings.Slope[i] * settings.Slope[3], 0.0f);
            constants.Offset[i] = settings.Offset[i] + settings.Offset[3];
            constants.Power[i] = (std::max)(settings.Power[i] * settings.Power[3], 0.01f);
        }
        constants.Saturation = (std::max)(settings.Saturation, 0.0f);
        constants.Enabled = 1.0f;
        return constants;
    }

}
