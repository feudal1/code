// BlkWithAttributeEntryPoint.cpp : CBlkWithAttributeEntryPoint 

#include "stdafx.h"
#include "resource.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

//-----------------------------------------------------------------------------

void CRXAddBlk()
{
	// 获得当前图形数据库的块表
	CRxDbBlockTable *pBlkTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getBlockTable(pBlkTbl, CRxDb::kForWrite);
	// 创建新的块表记录
	CRxDbBlockTableRecord *pBlkTblRcd;

 
	pBlkTblRcd = new CRxDbBlockTableRecord();
	// 根据用户的输入设置块表记录的名称
	CxCHAR  blkName[40];
	if (crxedGetStringB(CAXA::kFalse,_T("\n输入图块的名称："), blkName, _countof(blkName)) !=RTNORM)
	{
		pBlkTbl->close();
		delete pBlkTblRcd;
		return;
	}
	//int fasf = wcslen(blkName);
	pBlkTblRcd->setName(blkName);
	// 将块表记录添加到块表中
	CRxDbObjectId blkDefId;
	pBlkTbl->add(blkDefId, pBlkTblRcd);
	pBlkTbl->close();
	// 向块表记录中添加实体
	CRxGePoint3d ptStart(-10, 0, 0), ptEnd(10, 0, 0);
	CRxDbLine *pLine1 = new CRxDbLine(ptStart, ptEnd); // 创建一条直线
	ptStart.set(0, -10, 0);
	ptEnd.set(0, 10, 0);
	CRxDbLine *pLine2 = new CRxDbLine(ptStart, ptEnd); // 创建一条直线
	CRxGeVector3d vecNormal(0, 0, 1);
	CRxDbCircle *pCircle = new CRxDbCircle(CRxGePoint3d::kOrigin,
		vecNormal, 6);
	// 创建一个属性输入直径
	CRxDbAttributeDefinition *pAttDef = new CRxDbAttributeDefinition(ptEnd, _T("20"), _T("直径"), _T("输入直径"));
	pAttDef->setHeight(3.5);

	CRxDbObjectId entId;
	pBlkTblRcd->appendAcDbEntity(entId, pLine1);
	pBlkTblRcd->appendAcDbEntity(entId, pLine2);
	pBlkTblRcd->appendAcDbEntity(entId, pCircle);
	pBlkTblRcd->appendAcDbEntity(entId, pAttDef);
	// 关闭实体和块表记录
	  
	pLine1->close();
	pLine2->close();
	pCircle->close();
	pAttDef->close();
	pBlkTblRcd->close();
}


void CRxInsertBlk()
{
	// 获得用户输入的块定义名称
	CxCHAR blkName[40];
	if (crxedGetStringB(CAXA::kFalse, _T("\n输入图块的名称："), blkName, _countof(blkName)) !=RTNORM)
	{
		return;
	}
	// 获得当前数据库的块表
	CRxDbBlockTable *pBlkTbl;
	crxdbHostApplicationServices()->workingDatabase()->getBlockTable(pBlkTbl, CRxDb::kForWrite);
	// 查找用户指定的块定义是否存在
	CString strBlkDef;
	strBlkDef.Format(_T("%s"), blkName);
	if (!pBlkTbl->has(strBlkDef))
	{
		crxutPrintf(_T("\n当前图形中未包含指定名称的块定义！"));
		pBlkTbl->close();
		return;
	}
	// 获得用户输入的块参照的插入点
	crx_point pt;
	if (crxedGetPoint(NULL, _T("\n输入块参照的插入点："), pt) != RTNORM)
	{
		pBlkTbl->close();
		return;
	}
	CRxGePoint3d ptInsert = asPnt3d(pt);
	// 获得用户指定的块表记录
	CRxDbObjectId blkDefId;
	pBlkTbl->getAt(strBlkDef, blkDefId);
	// 创建块参照对象
	CRxDbBlockReference *pBlkRef = new CRxDbBlockReference();
	pBlkRef->setPosition(ptInsert);
	pBlkRef->setBlockTableRecord(blkDefId);

	// 将块参照添加到模型空间
	CRxDbBlockTableRecord *pBlkTblRcd;
	pBlkTbl->getAt(CRXDB_MODEL_SPACE, pBlkTblRcd,
		CRxDb::kForWrite);
	pBlkTbl->close();
	CRxDbObjectId entId;
	pBlkTblRcd->appendAcDbEntity(entId, pBlkRef);

	// 判断指定的块表记录是否包含属性定义
	CRxDbBlockTableRecord *pBlkDefRcd;
	crxdbOpenObject(pBlkDefRcd, blkDefId, CRxDb::kForRead);

	CRxDbBlockTableRecordIterator *pItr;
	pBlkDefRcd->newIterator(pItr,true,true);
	CRxDbEntity *pEnt;
	for (; !pItr->done(); pItr->step())
	{
		pItr->getEntity(pEnt, CRxDb::kForRead);
		// 检查是否是属性定义
		CRxDbAttributeDefinition *pAttDef;
		pAttDef = CRxDbAttributeDefinition::cast(pEnt);
		if (pAttDef != NULL)
		{
			// 创建一个新的属性对象
			CRxDbAttribute *pAtt = new CRxDbAttribute();
			// 从属性定义获得属性对象的对象特性
			pAtt->setPropertiesFrom(pAttDef);
			 
			CRxGePoint3d ptBase = pAttDef->position();
			ptBase += pBlkRef->position().asVector();
			pAtt->setPosition(ptBase);
			pAtt->setHeight(pAttDef->height());
			pAtt->setRotation(pAttDef->rotation());
			
			// 获得属性对象的Tag、Prompt和TextString
			CxCHAR *pStr;
			pStr = pAttDef->tag();
			pAtt->setTag(pStr);
			free(pStr);
			pStr = pAttDef->prompt();
			crxutPrintf(_T("%s%s"), _T("\n"), pStr);
			free(pStr);
				 
			pAtt->setTextString(_T("40"));
			// 向块参照追加属性对象
			pBlkRef->appendAttribute(pAtt);
			pAtt->close();
		}
		pEnt->close();
	}
	delete pItr;

	// 关闭数据库的对象
	pBlkRef->close();
	pBlkTblRcd->close();
	pBlkDefRcd->close();
}


//----- CBlkWithAttributeEntryPoint
class CBlkWithAttributeApp:public AcRxArxApp
{
public:
	CBlkWithAttributeApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here

		crxedRegCmds->addCommand(_T("CrxBlk"),_T("GAddBlk"),_T("addblk"),CRX_CMD_MODAL,&CRXAddBlk);
		crxedRegCmds->addCommand(_T("CrxBlk"),_T("GInsertBlk"),_T("Insertblk"),CRX_CMD_MODAL,&CRxInsertBlk);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("CrxBlk"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CBlkWithAttributeApp)