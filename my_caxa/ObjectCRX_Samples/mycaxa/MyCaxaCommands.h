#pragma once

void CmdCrossCenter();
void CmdClusterObb();
void CmdEntityObb();
void CmdBridgeStatus();
void CmdOpenDwg();
void CmdDeleteDashed();
void CmdAutoDimension();

void MyCaxaClearCommandOutput();
void MyCaxaCmdMsg(const TCHAR* fmt, ...);
void MyCaxaMarkCommandEntered();
void MyCaxaBridgeTrace(const TCHAR* fmt, ...);
