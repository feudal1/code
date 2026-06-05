// HelloWordMenuEntryPoint.cpp : CHelloWordMenuEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
#include "CrxCusUI.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")
#pragma comment(lib,"CrxUi.lib")
#define CMDchenliao cmdHello1()

void cmdHello1()
{
	crxutPrintf(_T("\nHello World!"));
}

//在标题栏中添加Hello按钮
void cmdHello()
{
	CRxUIManager* dasd = crxUIManager;
	CRxMenuBar* pMenuBar = dasd->getCRxMenuBar();
	unsigned int unCount = pMenuBar->getCount();
	CRxPopupMenu* pPopupMenu = pMenuBar->addPopupMenu(unCount, _T("Hello"));
	pPopupMenu->addMenuItem(0, _T("Hello world"), _T("GHello1"));
}

//-----------------------------------------------------------------------------
//----- CHelloWordMenuEntryPoint
class CHelloWordMenuApp:public AcRxArxApp
{
public:
	CHelloWordMenuApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);
		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("HelloApp"),_T("GHello"),_T("Hello"),ACRX_CMD_MODAL,&cmdHello);
		crxedRegCmds->addCommand(_T("HelloApp1"),_T("GHello1"),_T("Hello1"),ACRX_CMD_MODAL,&cmdHello1);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);
		crxedRegCmds->removeGroup(_T("HelloApp"));
		crxedRegCmds->removeGroup(_T("HelloApp1"));

		// TODO: Unload dependencies here
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CHelloWordMenuApp)