// CrxEntryPoint.cpp : MyCaxa CRX application entry point

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "cdscodes.h"

static bool InvokeCenterLineOnEntity(const crx_name ent)
{
	const int rt = crxedCommand(
		RTSTR, _T("centerl"),
		RTENAME, ent,
		RTNONE);

	return rt == RTNORM;
}

void CmdCrossCenter()
{
	crx_name ss;
	int rt = crxedSSGet(_T("_I"), NULL, NULL, NULL, ss);
	if (rt != RTNORM)
		rt = crxedSSGet(NULL, NULL, NULL, NULL, ss);

	if (rt != RTNORM)
	{
		crxutPrintf(_T("\nNo objects selected."));
		return;
	}

	long length = 0;
	crxedSSLength(ss, &length);

	int count = 0;
	for (long i = 0; i < length; ++i)
	{
		crx_name ent;
		crxedSSName(ss, i, ent);

		if (InvokeCenterLineOnEntity(ent))
			++count;
	}

	crxedSSFree(ss);
	crxutPrintf(_T("\nCenter line applied to %d object(s)."), count);
}

class CMyCaxaApp : public AcRxArxApp
{
public:
	CMyCaxaApp() : AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void* pkt)
	{
		AcRx::AppRetCode retCode = AcRxArxApp::On_kInitAppMsg(pkt);

		crxedRegCmds->addCommand(
			_T("MyCaxaApp"),
			_T("GCrossCenter"),
			_T("CrossCenter"),
			ACRX_CMD_MODAL,
			&CmdCrossCenter);

		return retCode;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void* pkt)
	{
		AcRx::AppRetCode retCode = AcRxArxApp::On_kUnloadAppMsg(pkt);
		crxedRegCmds->removeGroup(_T("MyCaxaApp"));
		return retCode;
	}

	virtual void RegisterServerComponents()
	{
	}
};

IMPLEMENT_ARX_ENTRYPOINT(CMyCaxaApp)
