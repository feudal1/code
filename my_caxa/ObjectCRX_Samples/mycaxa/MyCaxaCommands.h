#pragma once

void CmdCrossCenter();
void CmdClusterObb();
void CmdEntityObb();
void CmdBridgeStatus();
void CmdPluginInfo();
void CmdOpenDwg();
void CmdDeleteDashed();
void CmdAutoDimension();
void CmdReadSelectedGeometry();

void MyCaxaClearCommandOutput();
void MyCaxaCmdMsg(const TCHAR* fmt, ...);
void MyCaxaMarkCommandEntered();
void MyCaxaBridgeTrace(const TCHAR* fmt, ...);
