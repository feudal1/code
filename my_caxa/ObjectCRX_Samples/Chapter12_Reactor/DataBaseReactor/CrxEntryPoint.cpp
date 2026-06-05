// DataBaseReactorEntryPoint.cpp : CDataBaseReactorEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "SDatabaseReactor.h"
#include "dbapserv.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")
CSDatabaseReactor *gDbReactor = NULL;
//-----------------------------------------------------------------------------
//----- CDataBaseReactorEntryPoint
class CDataBaseReactorApp:public AcRxArxApp
{
public:
	CDataBaseReactorApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		if (gDbReactor == NULL)
			gDbReactor = new CSDatabaseReactor (crxdbHostApplicationServices()->workingDatabase());

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		// 将反应器对象移除
		if (gDbReactor!= NULL)
		{
			delete gDbReactor;
			gDbReactor = NULL;
		}

		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CDataBaseReactorApp)