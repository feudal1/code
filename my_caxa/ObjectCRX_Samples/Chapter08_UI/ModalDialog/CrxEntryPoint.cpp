// ModalDialogEntryPoint.cpp : CModalDialogEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "MfcDialog.h"
#include "CrxDialog.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")

//-----------------------------------------------------------------------------

void CRXMfcModal()
{
	// 显示MFC的模态对话框
	CMfcDialog theDialog;
	if (theDialog.DoModal() == IDOK)
	{
		AfxMessageBox(_T("关闭对话框！"));
	}
}

void CRXCrxModal()
{
	// 防止资源冲突
	CCrxModuleResourceOverride resOverride;
	// 显示ObjectCRX的模态对话框
	CCrxDialog theDialog;
	theDialog.DoModal();
}


//----- CModalDialogEntryPoint
class CModalDialogApp:public AcRxArxApp
{
public:
	CModalDialogApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here

		crxedRegCmds->addCommand(_T("ModalDialog"),_T("GMfcModalDialog"),_T("mfcmodaldialog"),CRX_CMD_MODAL,&CRXMfcModal);
		crxedRegCmds->addCommand(_T("ModalDialog"),_T("GCRXModalDialog"),_T("CRXmodaldialog"),CRX_CMD_MODAL,&CRXCrxModal);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("ModalDialog"));


		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CModalDialogApp)