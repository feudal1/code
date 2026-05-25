// Hello1EntryPoint.cpp : CHello1EntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")


void CRXAddXData()
{
	// 提示用户选择所要添加扩展数据的图形对象
	crx_name en;
	crx_point pt;
	if (crxedEntSel(_T("\n选择所要添加扩展数据的实体："), en, pt) != RTNORM)
		return;
	CRxDbObjectId entId;
	CDraft::ErrorStatus es = crxdbGetObjectId(entId, en);
	// 扩展数据的内容
	struct resbuf* pRb;
	CxCHAR appName[] = {_T("XData")};
	CxCHAR typeName[] = {_T("道路中心线")};
	// 注册应用程序名称
	crxdbRegApp(_T("XData"));
	// 创建结果缓冲区链表
	pRb = crxutBuildList(CRxDb::kDxfRegAppName, appName, //应用程序名称
		CRxDb::kDxfXdAsciiString, typeName, //字符串
		CRxDb::kDxfXdInteger32, 2,// 整数
		CRxDb::kDxfXdReal, 3.14, //实数
		CRxDb::kDxfXdWorldXCoord, pt, // 点坐标值
		RTNONE);
	// 为选择的实体添加扩展数据
	CRxDbEntity *pEnt;
	crxdbOpenCRxDbEntity(pEnt, entId, CRxDb::kForWrite);
	
	struct resbuf *pTemp;
	pTemp = pEnt->xData(_T("XData"));
	if (pTemp != NULL) // 如果已经包含扩展数据，就不再添加新的扩展数据
	{
		crxutRelRb(pTemp);
		crxutPrintf(_T("\n所选择的实体已经包含扩展数据！"));
	}
	else
	{
		pEnt->setXData(pRb);
	}
	pEnt->close();
	crxutRelRb(pRb);
}


void CRXViewXData()
{
	// 提示用户选择所要查看扩展数据的图形对象
	crx_name en;
	crx_point pt;
	if (crxedEntSel(_T("\n选择所要查看扩展数据的实体："), en, pt) != RTNORM)
		return;
	CRxDbObjectId entId;
	CDraft::ErrorStatus es = crxdbGetObjectId(entId, en);
	// 打开图形对象，查看是否包含扩展数据
	CRxDbEntity *pEnt;
	crxdbOpenCRxDbEntity(pEnt, entId, CRxDb::kForRead);
	struct resbuf *pRb;
	pRb = pEnt->xData(_T("XData"));
		pEnt->close();
	if (pRb != NULL)
	{
		// 在命令行显示所有的扩展数据
		struct resbuf *pTemp;
		pTemp = pRb;
		// 首先要跳过应用程序的名称这一项
		pTemp = pTemp->rbnext;
		crxutPrintf(_T("\n字符串类型的扩展数据是：%s"),
			pTemp->resval.rstring);
		pTemp = pTemp->rbnext;
		crxutPrintf(_T("\n整数类型的扩展数据是：%d"), pTemp->resval.rint);
		pTemp = pTemp->rbnext;
		crxutPrintf(_T("\n实数类型的扩展数据是：%.2f"),
			pTemp->resval.rreal);
		pTemp = pTemp->rbnext;
		crxutPrintf(_T("\n点坐标类型的扩展数据是：(%.2f, %.2f, %.2f)"),
			pTemp->resval.rpoint[X], pTemp->resval.rpoint[Y],
			pTemp->resval.rpoint[Z]);
		crxutRelRb(pRb);
	}
	else
	{
		crxutPrintf(_T("\n所选择的实体不包含任何的扩展数据！"));
	}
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
		crxedRegCmds->addCommand(_T("Xdata"),_T("GAddXData"),_T("addxdata"),CRX_CMD_MODAL,&CRXAddXData);
		crxedRegCmds->addCommand(_T("Xdata"),_T("GViewXData"),_T("viewxdata"),CRX_CMD_MODAL,&CRXViewXData);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("Xdata"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CHello1App)