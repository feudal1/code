// ResbufEntryPoint.cpp : CResbufEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "crxutcds.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CRXAddCircle1()
{

	// 调用crxedCommand函数创建圆
	crxedCommand(RTSTR, _T("Circle"), // 命令
		RTNONE); // 结束命令
}


void CRXADDCIRCLE2()
{
	struct resbuf *rb; // 结果缓冲区
	int rc = RTNORM; // 返回值
	// 创建结果缓冲区链表
	rb = crxutBuildList(RTSTR, _T("Circle"),
		RTNONE);
	// 创建圆
	if (rb != NULL)
	{
		rc = crxedCmd(rb);
	}
	// 检验返回值
	crxutRelRb(rb);
	// 进行缩放
	crxedCommand(RTSTR, _T("Zoom"), RTSTR, _T("E"), RTNONE);
}

//-----------------------------------------------------------------------------
//----- CResbufEntryPoint
class CResbufApp:public AcRxArxApp
{
public:
	CResbufApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("AddCircle1"),_T("GAddCircle1"),_T("LAddCircle1"),ACRX_CMD_MODAL,&CRXAddCircle1);
		crxedRegCmds->addCommand(_T("AddCircle2"),_T("GAddCircle2"),_T("LAddCircle2"),ACRX_CMD_MODAL,&CRXADDCIRCLE2);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("AddCircle1"));
		crxedRegCmds->removeGroup(_T("AddCircle2"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CResbufApp)