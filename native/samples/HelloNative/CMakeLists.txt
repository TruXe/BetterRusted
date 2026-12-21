cmake_minimum_required(VERSION 3.16)
project(HelloNative LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

set(BETTERRUSTED_NATIVE_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../.." CACHE PATH "Path to the BetterRusted native/ directory")

add_library(HelloNative SHARED HelloNative.cpp)
target_include_directories(HelloNative PRIVATE
    "${BETTERRUSTED_NATIVE_ROOT}/include"
    "${BETTERRUSTED_NATIVE_ROOT}/sdk")

# The host loads HelloNative.dll / HelloNative.so; drop the "lib" prefix on Linux.
set_target_properties(HelloNative PROPERTIES PREFIX "")

if(MSVC)
    target_compile_options(HelloNative PRIVATE /W4 /permissive- /EHsc)
    # Static CRT avoids requiring a matching VC++ redistributable on the server.
    set_property(TARGET HelloNative PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
else()
    target_compile_options(HelloNative PRIVATE -Wall -Wextra -Wpedantic)
    # Bundle libstdc++ so the plugin does not depend on the server's C++ runtime version.
    target_link_options(HelloNative PRIVATE -static-libstdc++ -static-libgcc)
endif()
