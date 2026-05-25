// ModelessDialogEntryPoint.cpp : CModelessDialogEntryPoint 

#include "stdafx.h"
#include "resource.h"

#include "ModelessDlg.h"
CModelessDlg *m_pDialog = NULL; // 非模态显示的窗体

void CRXModelessDlg()
{
	CCrxModuleResourceOverride resOverride;
	//以非模态方式启动对话框
	if (m_pDialog == NULL)
	{
		m_pDialog = new CModelessDlg(/*acedGetAcadFrame()*/);
		m_pDialog->Create(IDD_DIALOG_MODELESS);
		m_pDialog->ShowWindow(SW_SHOW);
	}
	else
	{
		m_pDialog->ShowWindow(SW_SHOW);
	}
}
//-----------------------------------------------------------------------------
#define szRDS _RXST("")


//-----------------------------------------------------------------------------
//----- CModelessDialogEntryPoint
class CModelessDialogApp:public AcRxArxApp
{
public:
	CModelessDialogApp():AcRxArxApp()
	{
	}
	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here
		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("ModelessDlg"),_T("GModelessDlg"),_T("LModelessDlg"),CRX_CMD_MODAL,&CRXModelessDlg);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("ModelessDlg"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CModelessDialogApp)