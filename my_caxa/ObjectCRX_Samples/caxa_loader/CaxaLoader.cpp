// CaxaLoader.cpp : caxa_loader CRX 入口 —— 热重载壳（常驻，从不卸载自己）

#include "stdafx.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "crxcmd.h"
#include "cdscodes.h"
#include "CaxaLoaderBridge.h"

void CaxaLoaderStatusCmd()
{
	CaxaLoaderStatus();
}

class CCaxaLoaderApp : public AcRxArxApp
{
public:
	CCaxaLoaderApp() : AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void* pkt)
	{
		AcRx::AppRetCode retCode = AcRxArxApp::On_kInitAppMsg(pkt);

		crxedRegCmds->addCommand(
			_T("CaxaLoader"),
			_T("GCaxaLoaderStatus"),
			_T("CaxaLoaderStatus"),
			ACRX_CMD_MODAL,
			&CaxaLoaderStatusCmd);

		StartCaxaLoader();

		crxutPrintf(
			_T("\n[CaxaLoader] 热重载壳已加载。桥: http://127.0.0.1:%d/ （reload-caxa.ps1 一条龙，CaxaLoaderStatus 查状态）"),
			GetCaxaLoaderPort());

		return retCode;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void* pkt)
	{
		AcRx::AppRetCode retCode = AcRxArxApp::On_kUnloadAppMsg(pkt);
		StopCaxaLoader();
		crxedRegCmds->removeGroup(_T("CaxaLoader"));
		return retCode;
	}

	virtual void RegisterServerComponents()
	{
	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCaxaLoaderApp)
