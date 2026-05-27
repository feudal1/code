#include "stdafx.h"

#include "MyCaxaSelection.h"

#include "MyCaxaCommands.h"

#include "crxutcds.h"

#include "crxedcds.h"

#include "crxdbcds.h"

#include "cdscodes.h"

#include "crxdb.h"

#include "dbhandle.h"



static std::vector<std::wstring> g_bridgeSelectionHandles;

static bool g_bridgeHttpInvoke = false;

static bool g_bridgeAllowInteractivePick = false;



void MyCaxaSetBridgeSelectionHandles(const std::vector<std::wstring>& handles)

{

	g_bridgeSelectionHandles = handles;

}



void MyCaxaClearBridgeSelectionHandles()

{

	g_bridgeSelectionHandles.clear();

}



bool MyCaxaHasBridgeSelectionHandles()

{

	return !g_bridgeSelectionHandles.empty();

}



void MyCaxaSetBridgeHttpInvocation(bool active)

{

	g_bridgeHttpInvoke = active;

}



bool MyCaxaIsBridgeHttpInvocation()

{

	return g_bridgeHttpInvoke;

}



void MyCaxaSetBridgeAllowInteractivePick(bool allow)

{

	g_bridgeAllowInteractivePick = allow;

}



bool MyCaxaIsBridgeAllowInteractivePick()

{

	return g_bridgeAllowInteractivePick;

}



static std::wstring NormalizeHandleText(const std::wstring& raw)

{

	std::wstring s;

	s.reserve(raw.size());

	for (wchar_t ch : raw)

	{

		if (ch == L' ' || ch == L'\t' || ch == L'\r' || ch == L'\n')

			continue;

		s += ch;

	}

	if (s.size() >= 2 && s[0] == L'0' && (s[1] == L'x' || s[1] == L'X'))

		s.erase(0, 2);

	return s;

}



static bool TryResolveEntityFromHandle(const std::wstring& handleText, crx_name ent)

{

	const std::wstring h = NormalizeHandleText(handleText);

	if (h.empty())

		return false;

	return crxdbHandEnt(h.c_str(), ent) == RTNORM;

}



static bool TryCopySelectionSetFromMode(const TCHAR* mode, crx_name outSs, long& outLength)

{

	outLength = 0;

	crx_name tmp = {};

	if (crxedSSGet(mode, NULL, NULL, NULL, tmp) != RTNORM)

		return false;



	crxedSSLength(tmp, &outLength);

	if (outLength <= 0)

	{

		crxedSSFree(tmp);

		return false;

	}



	outSs[0] = tmp[0];

	outSs[1] = tmp[1];

	return true;

}



static bool TryCopyAnyCurrentSelection(crx_name outSs, long& outLength)

{

	// crxedSSGetFirst 未随 CrxEdApi.dll 导出；用多种 SSGET 模式兼容预选/隐含选集。

	static const TCHAR* kModes[] = {

		_T("$"),

		_T("_$"),

		_T(":S"),

		_T("_I"),

		_T("I"),

		NULL,

		_T("P"),

	};

	for (const TCHAR* mode : kModes)

	{

		if (TryCopySelectionSetFromMode(mode, outSs, outLength))

			return true;

	}

	return false;

}



static bool BuildSelectionSetFromHandles(

	const std::vector<std::wstring>& handles,

	crx_name outSs,

	long& outLength)

{

	outLength = 0;

	if (handles.empty())

		return false;



	crx_name ss = {};

	bool haveSs = false;

	int resolved = 0;

	int failed = 0;



	for (const std::wstring& h : handles)

	{

		if (h.empty())

			continue;



		crx_name ent = {};

		if (!TryResolveEntityFromHandle(h, ent))

		{

			++failed;

			MyCaxaBridgeTrace(_T("BuildSelectionSetFromHandles: 无法解析句柄 [%s]"), h.c_str());

			continue;

		}

		++resolved;



		if (!haveSs)

		{

			if (crxedSSAdd(ent, NULL, ss) != RTNORM)

				continue;

			haveSs = true;

		}

		else

		{

			if (crxedSSAdd(ent, ss, ss) != RTNORM)

				continue;

		}

	}



	if (!haveSs)

	{

		MyCaxaBridgeTrace(

			_T("BuildSelectionSetFromHandles: resolved=%d failed=%d"),

			resolved,

			failed);

		return false;

	}



	outSs[0] = ss[0];

	outSs[1] = ss[1];

	crxedSSLength(outSs, &outLength);

	return outLength > 0;

}



static bool CollectHandlesFromSelectionSet(crx_name ss, std::vector<std::wstring>& outHandles)

{

	long length = 0;

	crxedSSLength(ss, &length);

	for (long i = 0; i < length; ++i)

	{

		crx_name ent = {};

		if (crxedSSName(ss, i, ent) != RTNORM)

			continue;



		CRxDbObjectId objId;

		if (crxdbGetObjectId(objId, ent) != CDraft::eOk)

			continue;



		TCHAR buf[64] = {};

		objId.handle().getIntoAsciiBuffer(buf);

		if (buf[0])

			outHandles.push_back(buf);

	}

	return !outHandles.empty();

}



bool MyCaxaCollectImpliedSelectionHandles(std::vector<std::wstring>& outHandles)

{

	outHandles.clear();



	crx_name ss = {};

	long length = 0;

	if (!TryCopyAnyCurrentSelection(ss, length))

		return false;



	const bool ok = CollectHandlesFromSelectionSet(ss, outHandles);

	crxedSSFree(ss);

	return ok;

}



int MyCaxaAcquireUserSelection(const TCHAR* prompt, crx_name ss)

{

	if (MyCaxaHasBridgeSelectionHandles())

	{

		long length = 0;

		if (BuildSelectionSetFromHandles(g_bridgeSelectionHandles, ss, length))

			return RTNORM;



		if (g_bridgeHttpInvoke)

		{

			MyCaxaCmdMsg(

				_T("\n无法根据 objectIds 解析选集。请确认句柄为当前图纸中的十六进制数据库句柄。"));

			return RTCAN;

		}

	}



	long length = 0;

	if (TryCopyAnyCurrentSelection(ss, length))

		return RTNORM;



	if (g_bridgeHttpInvoke && !g_bridgeAllowInteractivePick)

	{

		MyCaxaCmdMsg(

			_T("\n未选择对象。请先在 CAXA 中高亮预选图元，或在请求 JSON 中传入 objectIds。"));

		return RTCAN;

	}



	int rt = RTCAN;

	if (prompt)

		rt = crxedSSGet(prompt, NULL, NULL, NULL, ss);

	MyCaxaBridgeTrace(

		_T("MyCaxaAcquireUserSelection: rt=%d allowPick=%d bridge=%d"),

		rt,

		g_bridgeAllowInteractivePick ? 1 : 0,

		g_bridgeHttpInvoke ? 1 : 0);

	return rt;

}

