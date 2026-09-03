@echo off
setlocal
set "LINK_NAME=webchat_plugin"
set "LINK_TARGET=E:\code\KiraAI\data\plugins\%LINK_NAME%"

if exist "%LINK_TARGET%" (
    rmdir "%LINK_TARGET%" && echo [undeploy] removed: %LINK_TARGET%
) else (
    echo [undeploy] not deployed.
)
endlocal
