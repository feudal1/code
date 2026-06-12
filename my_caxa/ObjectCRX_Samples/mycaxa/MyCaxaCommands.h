#pragma once

void CmdCrossCenter();
void CmdClusterObb();
void CmdBridgeStatus();
void CmdOpenDwg();

void MyCaxaClearCommandOutput();
void MyCaxaCmdMsg(const TCHAR* fmt, ...);
void MyCaxaMarkCommandEntered();
void MyCaxaBridgeTrace(const TCHAR* fmt, ...);
