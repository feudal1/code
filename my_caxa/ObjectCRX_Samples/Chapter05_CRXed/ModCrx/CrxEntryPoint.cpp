// ModCrxEntryPoint.cpp : CModCrxEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxMod.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "crxutcds.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void ModOp()
{
	ModInit();
	double dR = 0.0;
	ModDoubleByStr(_T("半径长度"), &dR, 0, 1200);
	long lChoice(0);
	ModChoiceByStr(_T("hello world@world hello"), &lChoice);
	crx_point ptStart; // 起点
	// 提示用户选择后结束
	crxedGetPoint(NULL, _T("\n请操作立即菜单后，右键或者左键结束"), ptStart);
	crxutPrintf(_T("\n您选择的半径长度为%f"), dR );
	if (0 ==  lChoice)
	{
		crxutPrintf(_T("hello world"));
	}
	else
	{
		crxutPrintf(_T("world hello"));
	}
}
//-----------------------------------------------------------------------------
//----- CModCrxEntryPoint
class CModCrxApp:public AcRxArxApp
{
public:
	CModCrxApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("LModCrx"),_T("GModCrx"),_T("ModCrx"),ACRX_CMD_MODAL,&ModOp);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		
		crxedRegCmds->removeGroup(_T("LModCrx"));
		// TODO: Unload dependencies here
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CModCrxApp)