// Hello1EntryPoint.cpp : CHello1EntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")


void cmdHello()
{
  crxutPrintf(_T("\nHello World!")); //Êä³ö×Ö·û´®:hello world
}

//-----------------------------------------------------------------------------
//----- CHello1EntryPoint
class CHello1App:public AcRxArxApp
{
public:
	CHello1App():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("HelloApp"),_T("GHello"),_T("Hello"),ACRX_CMD_MODAL,&cmdHello);


		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("HelloApp"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CHello1App)