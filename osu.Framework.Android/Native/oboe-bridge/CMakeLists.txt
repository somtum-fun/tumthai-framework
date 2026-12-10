cmake_minimum_required(VERSION 3.22)
project(tumthai_oboe LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

if(NOT DEFINED OBOE_DIR)
    message(FATAL_ERROR "OBOE_DIR must be set to the Google Oboe source directory")
endif()

add_subdirectory("${OBOE_DIR}" "${CMAKE_CURRENT_BINARY_DIR}/oboe" EXCLUDE_FROM_ALL)

add_library(tumthai_oboe SHARED
    tumthai_oboe.cpp
)

target_compile_options(tumthai_oboe PRIVATE
    -O3
    -fvisibility=hidden
    -Wall
    -Wextra
)

# Android 15/16/17 16KB page-size alignment requirement.
target_link_options(tumthai_oboe PRIVATE
    -Wl,-z,max-page-size=16384
)

target_link_libraries(tumthai_oboe PRIVATE
    oboe
    log
    dl
)
