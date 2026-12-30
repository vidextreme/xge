# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Builds the managed projects with dotnet. Their csprojs place the output in gameroot/bin themselves, so this
# follows the default XGE_OUTPUT_DIR only. The NativeAOT test module is published for XGE_DOTNET_RID. xgEngineData also
# builds the built-in assets (gameroot/engine/data) when something changed.
if(NOT XGE_BUILD_MANAGED)
    return()
endif()

set(XGE_AOT_RUNTIME "" CACHE STRING "NativeAOT runtime version for GameDemoModule (empty: the version its csproj pins)")
set(_aotArgs "")
# Games built with this engine use the same version (templates/sdk/xge.Player.props).
set(_localProps "${XGE_ROOT}/../gameroot/sdk/xge.Local.props")
if(XGE_AOT_RUNTIME)
    set(_aotArgs -p:XGEAotRuntime=${XGE_AOT_RUNTIME})
    file(WRITE "${_localProps}" "<Project>
  <PropertyGroup>
    <XgeAotRuntime Condition=\"'\$(XgeAotRuntime)' == ''\">${XGE_AOT_RUNTIME}</XgeAotRuntime>
  </PropertyGroup>
</Project>
")
else()
    file(REMOVE "${_localProps}")
endif()

set(_managedConfig "$<IF:$<CONFIG:Debug>,Debug,Release>")
set(_managedProjects
    xgEditor.CoreCLR/xgEditor.CoreCLR.csproj
    xgHub.CoreCLR/xgHub.CoreCLR.csproj
    tools/xgEngineData/xgEngineData.csproj
    tools/xgScriptAnalyzer/xgScriptAnalyzer.csproj
    GameDemoModule/GameDemoModule.csproj)

set(_commands "")
foreach(project ${_managedProjects})
    list(APPEND _commands COMMAND ${XGE_DOTNET} build "${XGE_ROOT}/${project}" -c ${_managedConfig} -nologo -v:m
        -p:XGERid=${XGE_DOTNET_RID} ${_aotArgs})
endforeach()

add_custom_target(xge_managed ALL ${_commands} WORKING_DIRECTORY "${XGE_ROOT}" COMMENT "Building managed projects" VERBATIM)
add_dependencies(xge_managed xge_reflect xgScriptNative xgGameKernel)
