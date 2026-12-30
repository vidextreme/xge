// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests that gameconfig.json can set every field of EngineConfig and of a script module: a field whose type the reader
// doesn't know would be skipped without a word.

#include <algorithm>
#include <cstring>
#include "SceneRig.h"
#include "Verify.h"
#include "xgEngineDef.h"
#include "xgJSON.h"
#include "xgReflectJSON.h"
#include "xgStream.h"
#include "xgTypeRegistry.h"

using namespace xg;

namespace
{
    class Text final : public Stream
    {
    public:
        explicit Text(const char* text) : _text(text), _length(static_cast<long>(std::strlen(text))) {}

        int Read(void* buffer, int size) override
        {
            const int count = (std::min)(size, static_cast<int>(_length - _position));
            std::memcpy(buffer, _text + _position, static_cast<size_t>(count));
            _position += count;
            return count;
        }
        int Write(const void*, int) override { return 0; }
        bool Seek(long, FileOrigin) override { return false; }
        bool Eof() const override { return _position >= _length; }
        long Length() const override { return _length; }
        long Position() const override { return _position; }

    private:
        const char* _text;
        long _length;
        long _position = 0;
    };

    void TestFieldTypes(TypeRegistry* types, const char* name)
    {
        const TypeSchema* schema = types->Get(name);
        XG_CHECK(schema && schema->FieldCount > 0);
        for (uint32_t i = 0; schema && i < schema->FieldCount; ++i)
            XG_VERIFY(schema->Fields[i].Name, schema->Fields[i].ValueKind != ValueType::None);
    }

    void TestNumbers(TypeRegistry* types)
    {
        Text text(R"({ "EngineConfig": { "WindowWidth": 1100, "WindowHeight": 680, "FixedUpdateHz": 30, "MaxFixedSteps": 7,
            "LightShadowAtlas": 2048, "ShadowResolution": 1024, "SoftShadows": 2, "AntiAliasing": 1, "JobWorkers": 3 } })");
        JSON json;
        EngineConfig config;
        ReflectStringStore strings;
        XG_CHECK(json.Load(text));
        XG_CHECK(ReadReflected(json, *types->Get(EngineConfig::TypeName), &config, strings, EngineConfig::TypeName));
        XG_CHECK(config.WindowWidth == 1100 && config.WindowHeight == 680);
        XG_CHECK(config.FixedUpdateHz == 30 && config.MaxFixedSteps == 7);
        XG_CHECK(config.LightShadowAtlas == 2048 && config.ShadowResolution == 1024);
        XG_CHECK(config.SoftShadows == 2 && config.AntiAliasing == 1);
        XG_CHECK(config.JobWorkers == 3);
    }

    void RunConfig()
    {
        verify::SceneRig rig({});
        TypeRegistry* types = rig.GetEngine().GetTypeRegistry();
        TestFieldTypes(types, EngineConfig::TypeName);
        TestFieldTypes(types, ScriptModuleDesc::TypeName);
        TestNumbers(types);
    }

    verify::VerifyGroup _config("config", RunConfig);
}
