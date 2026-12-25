cmake_minimum_required(VERSION 3.20)
project(anaquel-shell VERSION 0.1 LANGUAGES CXX)

# Native KDE shell for the anaquel-core program: Qt Widgets + KDE Frameworks, because the file view (KDirOperator) and the
# Okular KPart are widgets. No ECM: nothing here needs its macros.
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_AUTOMOC ON)
set(CMAKE_EXPORT_COMPILE_COMMANDS ON)

find_package(Qt6 REQUIRED COMPONENTS Widgets Network Test Pdf WebEngineWidgets Multimedia)
foreach(framework CoreAddons I18n KIO Parts XmlGui GlobalAccel)
    find_package(KF6${framework} REQUIRED)
endforeach()

add_executable(anaquel
    src/main.cpp
    src/MainWindow.cpp
    src/CoreClient.cpp
    src/BaseTree.cpp
    src/DevonthinkPanel.cpp
    src/DevonthinkTab.cpp
    src/PreviewPane.cpp
    src/SearchResults.cpp
    src/FolderPicker.cpp
    src/Dialogs.cpp
    src/FeedsPanel.cpp
    src/SettingsTabs.cpp
    src/AudioDialog.cpp
    src/BasePicker.cpp
    src/AboutDialog.cpp
    src/PdfPagesDialog.cpp
    src/SummaryDialog.cpp
    src/AudioNoteDialog.cpp
    src/AnnotationsDialog.cpp
)
target_link_libraries(anaquel PRIVATE
    Qt6::Widgets Qt6::Network Qt6::Test Qt6::Pdf Qt6::WebEngineWidgets Qt6::Multimedia
    KF6::CoreAddons KF6::I18n KF6::KIOCore KF6::KIOWidgets KF6::KIOFileWidgets KF6::Parts KF6::XmlGui KF6::GlobalAccel)
target_compile_options(anaquel PRIVATE -Wall -Wextra)

# User install: cmake --install build --prefix ~/.local  (the launcher gets the absolute path, so the PATH does not matter)
include(GNUInstallDirs)
install(TARGETS anaquel RUNTIME DESTINATION ${CMAKE_INSTALL_BINDIR})
install(FILES ${CMAKE_SOURCE_DIR}/../../docs/MANUAL.md DESTINATION ${CMAKE_INSTALL_DATADIR}/anaquel)
# Written at install time: the prefix of «--prefix» is not known when CMake configures
install(CODE "
    set(CMAKE_INSTALL_FULL_BINDIR \"\${CMAKE_INSTALL_PREFIX}/${CMAKE_INSTALL_BINDIR}\")
    configure_file(\"${CMAKE_SOURCE_DIR}/data/anaquel.desktop.in\"
        \"\$ENV{DESTDIR}\${CMAKE_INSTALL_PREFIX}/${CMAKE_INSTALL_DATADIR}/applications/anaquel.desktop\" @ONLY)
")
