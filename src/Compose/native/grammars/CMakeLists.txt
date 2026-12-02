cmake_minimum_required(VERSION 3.13)

project(ComposeTreeSitterGrammars LANGUAGES C)

if(NOT COMPOSE_RUNTIME_OUTPUT_DIRECTORY)
    message(FATAL_ERROR "COMPOSE_RUNTIME_OUTPUT_DIRECTORY must be set.")
endif()

set(COMPOSE_GRAMMAR_OUTPUT_DIRECTORY "${COMPOSE_RUNTIME_OUTPUT_DIRECTORY}")

foreach(CONFIG Debug Release RelWithDebInfo MinSizeRel)
    string(TOUPPER "${CONFIG}" CONFIG_UPPER)
    set(CMAKE_LIBRARY_OUTPUT_DIRECTORY_${CONFIG_UPPER} "${COMPOSE_GRAMMAR_OUTPUT_DIRECTORY}")
    set(CMAKE_RUNTIME_OUTPUT_DIRECTORY_${CONFIG_UPPER} "${COMPOSE_GRAMMAR_OUTPUT_DIRECTORY}")
endforeach()
set(CMAKE_LIBRARY_OUTPUT_DIRECTORY "${COMPOSE_GRAMMAR_OUTPUT_DIRECTORY}")
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY "${COMPOSE_GRAMMAR_OUTPUT_DIRECTORY}")

add_library(tree-sitter-xml SHARED
    vendor/tree-sitter-xml-0.7.0/src/parser.c
    vendor/tree-sitter-xml-0.7.0/src/scanner.c)
target_include_directories(tree-sitter-xml PRIVATE
    vendor/tree-sitter-xml-0.7.0/src)
set_target_properties(tree-sitter-xml PROPERTIES
    C_STANDARD 11
    C_STANDARD_REQUIRED ON
    POSITION_INDEPENDENT_CODE ON)

add_library(tree-sitter-yaml SHARED
    vendor/tree-sitter-yaml-0.7.2/src/parser.c
    vendor/tree-sitter-yaml-0.7.2/src/scanner.c)
target_include_directories(tree-sitter-yaml PRIVATE
    vendor/tree-sitter-yaml-0.7.2/src)
set_target_properties(tree-sitter-yaml PROPERTIES
    C_STANDARD 11
    C_STANDARD_REQUIRED ON
    POSITION_INDEPENDENT_CODE ON)
