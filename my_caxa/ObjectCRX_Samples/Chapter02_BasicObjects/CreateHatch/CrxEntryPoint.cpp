// CreateHatchEntryPoint.cpp : CCreateHatchEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "CreateEnts.h"
#include "crxedcds.h"
#include "cdscodes.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

//添加填充
void CRXCreateHatch()
{
	// 提示用户选择填充边界
	crx_name ss;
	int rt = crxedSSGet(NULL, NULL, NULL, NULL, ss);
	CRxDbObjectIdArray objIds;
	// 初始化填充边界的ID数组
	if (rt == RTNORM)
	{
		long length;
		crxedSSLength(ss, &length);
		for (int i = 0; i < length; i++)
		{
			crx_name ent;
			crxedSSName(ss, i, ent);
			CRxDbObjectId objId;
			crxdbGetObjectId(objId, ent);
			objIds.append(objId);
		}
	}
	crxedSSFree(ss); // 释放选择集
	CCreateEnts::CreateHatch(objIds, _T("SOLID"), true);
}

//-----------------------------------------------------------------------------
//----- CCreateHatchEntryPoint
class CCreateHatchApp:public AcRxArxApp
{
public:
	CCreateHatchApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreateHatch"),_T("GCreateHatch"),_T("LCreateHatch"),ACRX_CMD_MODAL,&CRXCreateHatch);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CreateHatch"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreateHatchApp)