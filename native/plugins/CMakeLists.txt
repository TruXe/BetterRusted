# Builds every BetterRusted C++ plugin in this folder.
#   cmake -S native/plugins -B build/plugins
#   cmake --build build/plugins --config Release
# Outputs <Name>.dll / <Name>.so in build/plugins/out; copy them into <server>/betterrusted/native/.
cmake_minimum_required(VERSION 3.16)
project(BetterRustedPlugins LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

set(BETTERRUSTED_NATIVE_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/.." CACHE PATH "Path to the BetterRusted native/ directory")
set(BR_PLUGIN_OUT "${CMAKE_BINARY_DIR}/out")

function(br_add_plugin name)
    add_library(${name} SHARED ${name}/${name}.cpp)
    target_include_directories(${name} PRIVATE
        "${BETTERRUSTED_NATIVE_ROOT}/include"
        "${BETTERRUSTED_NATIVE_ROOT}/sdk"
        "${BETTERRUSTED_NATIVE_ROOT}/third_party"
        "${CMAKE_CURRENT_SOURCE_DIR}/common")
    set_target_properties(${name} PROPERTIES
        PREFIX ""
        RUNTIME_OUTPUT_DIRECTORY "${BR_PLUGIN_OUT}"
        RUNTIME_OUTPUT_DIRECTORY_RELEASE "${BR_PLUGIN_OUT}"
        RUNTIME_OUTPUT_DIRECTORY_DEBUG "${BR_PLUGIN_OUT}"
        LIBRARY_OUTPUT_DIRECTORY "${BR_PLUGIN_OUT}")
    if(MSVC)
        target_compile_options(${name} PRIVATE /W4 /permissive- /EHsc /utf-8)
        set_property(TARGET ${name} PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
    else()
        target_compile_options(${name} PRIVATE -Wall -Wextra -Wpedantic)
        target_link_options(${name} PRIVATE -static-libstdc++ -static-libgcc)
    endif()
endfunction()

br_add_plugin(BetterChat)
br_add_plugin(BetterLoot)
br_add_plugin(Kits)
br_add_plugin(BetterMap)
br_add_plugin(BetterElectricity)
br_add_plugin(OutpostShop)
br_add_plugin(BetterStacks)
br_add_plugin(GroupShare)
br_add_plugin(BetterPVEZ)
br_add_plugin(BetterUpdate)
