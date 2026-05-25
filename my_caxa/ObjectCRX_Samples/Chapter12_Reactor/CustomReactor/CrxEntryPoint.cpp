// CustomReactorEntryPoint.cpp : CCustomReactorEntryPoint 

#include "stdafx.h"
#include "resource.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")
#include "CmdMonitorReactor.h"


// 编辑反应器
CCmdMonitorReactor   *gEditorReactor = NULL; 



//-----------------------------------------------------------------------------
//----- CCustomReactorEntryPoint
class CCustomReactorApp:public AcRxArxApp
{
public:
	CCustomReactorApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		// 创建编辑反应器对象实例
		if (gEditorReactor == NULL)
			gEditorReactor = new CCmdMonitorReactor ();


		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		// 将反应器对象移除
		if (gEditorReactor!= NULL)
		{
			delete gEditorReactor;
			gEditorReactor = NULL;
		}

		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCustomReactorApp)