// Hello1EntryPoint.cpp : CHello1EntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")


//void CRXAddXRecord()
//{
//	//// 提示用户选择所要添加扩展记录的图形对象
//	crx_name en;
//	crx_point pt;
//	if (crxedEntSel(_T("\n选择所要添加扩展记录的实体："), en, pt) != RTNORM)
//		return;
//	 
//		CRxDbObjectId entId; // 要添加扩展记录的实体ID
//	CDraft::ErrorStatus es = crxdbGetObjectId(entId, en);
//	CRxDbXrecord *pXrec = new CRxDbXrecord;
//	CRxDbObject *pObj;
//	CRxDbObjectId dictObjId, xRecObjId;
//	CRxDbDictionary *pDict;
//	// 要在扩展记录中保存的字符串
//	CxCHAR entType[] = {_T("直线")};
//	struct resbuf* pRb;
//	// 向实体中添加扩展字典
//	crxdbOpenObject(pObj, entId, CRxDb::kForWrite);
//	pObj->createExtensionDictionary();
//	dictObjId = pObj->extensionDictionary();
//	pObj->close();
//	// 向扩展字典中添加一条记录
//	crxdbOpenObject(pDict, dictObjId, CRxDb::kForWrite);
//	pDict->setAt(_T("XRecord"), pXrec, xRecObjId);
//	pDict->close();
//	// 设置扩展记录的内容
//	pRb = crxutBuildList(CRxDb::kDxfText, entType,
//		CRxDb::kDxfInt32, 12,
//		CRxDb::kDxfReal, 3.14,
//		CRxDb::kDxfXCoord, pt,
//		RTNONE);
//	pXrec->setFromRbChain(*pRb);
//	pXrec->close();
//	crxutRelRb(pRb);
//}
//
//
//void CRXVIEWXRECORD()
//{
//	// 提示用户选择所要查看扩展记录的图形对象
//	crx_name en;
//	crx_point pt;
//	if (crxedEntSel(_T("\n选择所要查看扩展记录的实体："), en, pt) != RTNORM)
//		return;
//	CRxDbObjectId entId;
//	CDraft::ErrorStatus es = crxdbGetObjectId(entId, en);
//	// 打开图形对象，获得实体扩展字典的ObjectId
//	CRxDbEntity *pEnt;
//	crxdbOpenCRxDbEntity(pEnt, entId, CRxDb::kForRead);
//
//
//	CRxDbObjectId dictObjId = pEnt->extensionDictionary();
//
//
//	pEnt->close();
//	// 查看实体是否包含扩展字典
//	if (dictObjId == CRxDbObjectId::kNull)
//	{
//		crxutPrintf(_T("\n所选择的实体不包含扩展字典!"));
//		return;
//	}
//	// 打开扩展字典，获得与关键字“XRecord”关联的扩展记录
//	CRxDbDictionary *pDict;
//	CRxDbXrecord *pXrec;
//	crxdbOpenObject(pDict, dictObjId, CRxDb::kForRead);
//	pDict->getAt(_T("XRecord"), (CRxDbObject*&)pXrec, CRxDb::kForRead);
//	pDict->close();
//	// 获得扩展记录的数据链表并关闭扩展数据对象
//	struct resbuf *pRb;
//	pXrec->rbChain(&pRb);
//	pXrec->close();
//  
//		if (pRb != NULL)
//		{
//			// 在命令行显示扩展记录内容
//			struct resbuf *pTemp;
//			pTemp = pRb;
//			crxutPrintf(_T("\n字符串类型的扩展数据是：%s"),
//				pTemp->resval.rstring);
//			pTemp = pTemp->rbnext;
//			crxutPrintf(_T("\n整数类型的扩展数据是：%d"), pTemp->resval.rint);
//			pTemp = pTemp->rbnext;
//			crxutPrintf(_T("\n实数类型的扩展数据是：%.2f"),
//				pTemp->resval.rreal);
//			pTemp = pTemp->rbnext;
//			crxutPrintf(_T("\n点坐标类型的扩展数据是：(%.2f, %.2f, %.2f)"),
//				pTemp->resval.rpoint[X], pTemp->resval.rpoint[Y],
//				pTemp->resval.rpoint[Z]);
//			crxutRelRb(pRb);
//		}
//}

void CRXAddNameDict()
{
	// 要在扩展记录中保存的字符串
	CxCHAR entType[] = {_T("直线")};
	struct resbuf *pRb;

 
		// 获得有名对象字典，向其中添加指定的字典项
		CRxDbDictionary *pNameObjDict, *pDict;
	crxdbHostApplicationServices()->workingDatabase()
		->getNamedObjectsDictionary(pNameObjDict,
		CRxDb::kForWrite);
	// 检查所要添加的字典项是否已经存在
	CRxDbObjectId dictObjId;
	if (pNameObjDict->getAt(_T("MyDict"), (CRxDbObject*&)pDict,
		CRxDb::kForWrite) == CDraft::eKeyNotFound)
	{
		pDict = new CRxDbDictionary;
		pNameObjDict->setAt(_T("MyDict"), pDict, dictObjId);
		pDict->close();
	}
	pNameObjDict->close();
	// 向新建的字典中添加一个扩展记录
	CRxDbObjectId xrecObjId;
	CRxDbXrecord *pXrec = new CRxDbXrecord;
	crxdbOpenObject(pDict, dictObjId, CRxDb::kForWrite);
	pDict->setAt(_T("XRecord"), pXrec, xrecObjId);
	pDict->close();
	// 设置扩展记录的内容
	crx_point pt;
	pt[X] = 100;
	pt[Y] = 100;
	pt[Z] = 0;
	pRb = crxutBuildList(CRxDb::kDxfText, entType,
		CRxDb::kDxfInt32, 12,
		CRxDb::kDxfReal, 3.14,
		CRxDb::kDxfXCoord, pt,
		RTNONE);
	pXrec->setFromRbChain(*pRb);
	pXrec->close();
	crxutRelRb(pRb);
}


void CRXViewNameDict()
{
	// 获得对象有名字典中指定的字典项
	AcDbDictionary *pNameObjDict, *pDict;
	CDraft::ErrorStatus es;
	acdbHostApplicationServices()->workingDatabase()
		->getNamedObjectsDictionary(pNameObjDict,
		AcDb::kForRead);
	es = pNameObjDict->getAt(_T("MyDict"), (AcDbObject*&)pDict,
		AcDb::kForRead);
	pNameObjDict->close();
	// 如果不存在指定的字典项，退出程序
	if (es == CDraft::eKeyNotFound)
		return;
	// 获得指定的对象字典
	AcDbXrecord *pXrec;
	pDict->getAt(_T("XRecord"), (AcDbObject*&)pXrec, AcDb::kForRead);
	pDict->close();
	// 获得扩展记录的数据链表并关闭扩展数据对象
	struct resbuf *pRb;
	pXrec->rbChain(&pRb);
	pXrec->close();
	if (pRb != NULL)
	{
		// 在命令行显示扩展记录内容
		struct resbuf *pTemp;
		pTemp = pRb;
		acutPrintf(_T("\n字符串类型的扩展数据是：%s"),
			pTemp->resval.rstring);
		pTemp = pTemp->rbnext;

	 
			acutPrintf(_T("\n整数类型的扩展数据是：%d"), pTemp->resval.rint);
		pTemp = pTemp->rbnext;
		acutPrintf(_T("\n实数类型的扩展数据是：%.2f"),
			pTemp->resval.rreal);
		pTemp = pTemp->rbnext;
		acutPrintf(_T("\n点坐标类型的扩展数据是：(%.2f, %.2f, %.2f)"),
			pTemp->resval.rpoint[X], pTemp->resval.rpoint[Y],
			pTemp->resval.rpoint[Z]);
		acutRelRb(pRb);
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
		

		crxedRegCmds->addCommand(_T("CRxDict"),_T("GAddNameDict"),_T("addnamedict"),ACRX_CMD_MODAL,&CRXAddNameDict);
		crxedRegCmds->addCommand(_T("CRxDict"),_T("GViewNameDict"),_T("viewnamedict"),ACRX_CMD_MODAL,&CRXViewNameDict);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("CRxXRecord"));
		crxedRegCmds->removeGroup(_T("CRxDict"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CHello1App)