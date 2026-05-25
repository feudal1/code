// CreateModifyLineEntryPoint.cpp : CCreateModifyLineEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
#include "crxDefine.h"

#include "dbents.h"
#include "CRxDefine.h"
#include "dbsymtb.h"
#include "crxcmd.h"
#include "CreateLine.h"
#include "ModifyLine.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")



void LineChangeColor()
{
	//创建直线
	CRxGePoint3d pt3dStart(0,0,0);
	CRxGePoint3d pt3dEnd(100,100,0);
	CRxDbObjectId lineId;

    lineId=CCreateLine::CreateLine(pt3dStart,pt3dEnd);

	//修改直线
	CModifyLine::ChangeColor(lineId,2);

}
//-----------------------------------------------------------------------------
//----- CCreateModifyLineEntryPoint
class CCreateModifyLineApp:public AcRxArxApp
{
public:
	CCreateModifyLineApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		CxRx::AppRetCode retCode =CRxCrxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreateModifyLine"),_T("CMLine"),_T("cmline"),CRX_CMD_MODAL,&LineChangeColor);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CreateModifyLine"));

		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreateModifyLineApp)