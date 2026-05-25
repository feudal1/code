#include "StdAfx.h"
#include "CreateEnts.h"
#include "dbhatch.h"
#include "dbapserv.h"
#include "dbsymtb.h"


CCreateEnts::CCreateEnts(void)
{
}


CCreateEnts::~CCreateEnts(void)
{
}

CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt)
{
	// 获得指向块表的指针
	CRxDbBlockTable *pBlockTable;
	crxdbHostApplicationServices()->workingDatabase()->getSymbolTable(pBlockTable, CRxDb::kForRead);


	// 获得指向特定的块表记录（模型空间）的指针
	CRxDbBlockTableRecord *pBlockTableRecord;
	pBlockTable->getAt(CRXDB_MODEL_SPACE, pBlockTableRecord,CRxDb::kForWrite);

	// 将AcDbLine类的对象添加到块表记录中
	CRxDbObjectId lineId;
	pBlockTableRecord->appendAcDbEntity(lineId, pEnt);


	// 关闭图形数据库的各种对象
	pBlockTable->close();
	pBlockTableRecord->close();
	pEnt->close();

	return lineId;
}

//创建填充
CRxDbObjectId CCreateEnts::CreateHatch(CRxDbObjectIdArray objIds,const CxCHAR* patName, bool bAssociative)
{
	CDraft::ErrorStatus es;
	CRxDbHatch *pHatch = new CRxDbHatch();
	//设置填充平面
	CRxGeVector3d normal(0, 0, 1);
	pHatch->setNormal(normal);
	pHatch->setElevation(0);
	// 设置关联性
	pHatch->setAssociative(bAssociative);
	// 设置填充图案
	pHatch->setPattern(CRxDbHatch::kPreDefined, patName);
	// 添加填充边界
	es = pHatch->appendLoop(CRxDbHatch::kExternal, objIds);
	//添加到模型空间
	CRxDbObjectId hatchId;
	hatchId = CCreateEnts::AddToModelSpace(pHatch);
	// 如果是关联性的填充，将填充对象与边界绑定，以便使其能获得边界对象修改的通知
	if (bAssociative)
	{
		CRxDbEntity *pEnt;
		for (int i = 0; i < objIds.length(); i++)
		{
			es = crxdbOpenCRxDbEntity(pEnt, objIds[i],CRxDb::kForWrite);
			if (es == CDraft::eOk)
			{
				//添加一个永久反应器
				/*pEnt->addPersistentReactor(hatchId);*/
				pEnt->close();
			}
		}
	}
	return hatchId;
}