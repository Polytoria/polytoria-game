cmake_minimum_required(VERSION 3.22)
project(luau LANGUAGES CXX)

set(LUAU_DIR ${CMAKE_CURRENT_SOURCE_DIR}/../luau)

set(LUAU_SOURCES)
foreach(module Common Ast Bytecode Compiler VM)
    file(GLOB module_sources CONFIGURE_DEPENDS ${LUAU_DIR}/${module}/src/*.cpp)
    list(APPEND LUAU_SOURCES ${module_sources})
endforeach()

add_library(luau ${LUAU_SOURCES})

target_compile_features(luau PUBLIC cxx_std_17)
set_target_properties(luau PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN ON
)

target_include_directories(luau
    PUBLIC
        ${LUAU_DIR}/Common/include
        ${LUAU_DIR}/Ast/include
        ${LUAU_DIR}/Bytecode/include
        ${LUAU_DIR}/Compiler/include
        ${LUAU_DIR}/VM/include
    PRIVATE
        ${LUAU_DIR}/VM/src
)

if(BUILD_SHARED_LIBS)
    if(MSVC)
        set(LUAU_API "extern \"C\" __declspec(dllexport)")
    else()
        set(LUAU_API "extern \"C\" __attribute__((visibility(\"default\")))")
    endif()
else()
    set(LUAU_API "extern \"C\"")
endif()

target_compile_definitions(luau PRIVATE
    LUA_USE_LONGJMP=1
    "LUA_API=${LUAU_API}"
    "LUACODE_API=${LUAU_API}"
)

if(MSVC)
    target_compile_definitions(luau PRIVATE _CRT_SECURE_NO_WARNINGS)
    target_compile_options(luau PRIVATE /MP)

    set_property(TARGET luau PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded")

    if(CMAKE_CXX_COMPILER_ID STREQUAL "MSVC" AND MSVC_VERSION GREATER_EQUAL 1924)
        set_source_files_properties(${LUAU_DIR}/VM/src/lvmexecute.cpp PROPERTIES COMPILE_FLAGS /d2ssa-pre-)
    endif()
else()
    target_compile_options(luau PRIVATE -fno-math-errno)
endif()

foreach(config "" _DEBUG _RELEASE _RELWITHDEBINFO _MINSIZEREL)
    set_target_properties(luau PROPERTIES
        ARCHIVE_OUTPUT_DIRECTORY${config} ${CMAKE_BINARY_DIR}/out
        LIBRARY_OUTPUT_DIRECTORY${config} ${CMAKE_BINARY_DIR}/out
        RUNTIME_OUTPUT_DIRECTORY${config} ${CMAKE_BINARY_DIR}/out
    )
endforeach()
