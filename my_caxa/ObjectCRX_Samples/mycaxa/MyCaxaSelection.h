#pragma once

#include "cdsdef.h"
#include <vector>
#include <string>

/** HTTP 桥 API 传入的 objectIds（数据库句柄）；命令内优先于 _I / 交互选集。 */
void MyCaxaSetBridgeSelectionHandles(const std::vector<std::wstring>& handles);
void MyCaxaClearBridgeSelectionHandles();
bool MyCaxaHasBridgeSelectionHandles();

/** HTTP 桥调用期间为 true：默认不弹出交互选集，仅用句柄 / 当前预选。 */
void MyCaxaSetBridgeHttpInvocation(bool active);
bool MyCaxaIsBridgeHttpInvocation();

/** sendStringToExecute 延迟 CRX 路径：允许弹出交互选集（无预选时）。 */
void MyCaxaSetBridgeAllowInteractivePick(bool allow);
bool MyCaxaIsBridgeAllowInteractivePick();

/**
 * 获取用户选集：桥句柄 → 当前预选(NULL) → _I → P →（非 HTTP 时）交互提示。
 * @return RTNORM 成功，否则取消/失败。
 */
int MyCaxaAcquireUserSelection(const TCHAR* prompt, crx_name ss);

/** 读取当前隐含选集（_I），导出为数据库句柄十六进制字符串。 */
bool MyCaxaCollectImpliedSelectionHandles(std::vector<std::wstring>& outHandles);
